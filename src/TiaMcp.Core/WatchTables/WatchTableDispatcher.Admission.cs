using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Engineering;
using TiaMcp.Core.EngineeringJobs;

namespace TiaMcp.Core.WatchTables;

public sealed partial class WatchTableDispatcher
{
    // Called only from Forward, after the existing dispatcher semaphore is held.
    private async Task<JsonElement> ForwardAdmitted(string operation, object? arguments, CancellationToken token)
    {
        if (operation.StartsWith("mutation_", StringComparison.Ordinal))
            throw new BridgeException("InternalOperation", "Native mutation admission protocol is private to the dispatcher.");
        var admissions = new EngineeringMutationAdmissionStore(root);
        if (operation == "engineering_mutation_admission_status")
        {
            var request = JsonSerializer.SerializeToNode(arguments, BridgeProtocol.Json)!.AsObject();
            return Element(admissions.Read(Text(request, "admissionId")));
        }
        // A reply that has arrived for an interrupted dispatch settles its admission before anything is admitted against it.
        await SettleArrivedReplies();
        if (operation == "project_save") AwaitingReplyBusy(admissions.RefuseWhileAProjectIsHeld);
        if (!EngineeringMutationAdmissionStore.IsMutation(operation)) return await native.CallAsync(operation, arguments, token);
        var args = JsonSerializer.SerializeToNode(arguments ?? new { }, BridgeProtocol.Json)!.AsObject();
        // Preserve legacy artifact subdirectories, but bind them to this coordinator's ownership root.
        if (args["artifactDirectory"] is not null)
        {
            if (args["artifactDirectory"] is not JsonValue location || !location.TryGetValue<string>(out string? path) || path is null)
                throw new BridgeException("ArtifactRootMismatch", "Mutation artifactDirectory must be an absolute path string.");
            if (!Path.IsPathFullyQualified(path)) throw new BridgeException("ArtifactRootMismatch", "Mutation artifacts require an absolute path within the configured artifact root.");
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!string.Equals(full, Path.TrimEndingDirectorySeparator(root), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                try { _ = PackageStorage.Under(root, PackageStorage.Relative(Path.GetRelativePath(root, full))); }
                catch (BridgeException) { throw new BridgeException("ArtifactRootMismatch", "Mutation artifacts must stay within the configured artifact root."); }
            }
            PackageStorage.EnsureNoLinks(full); _ = EngineeringResourceKey.ForPath("workspace", full);
        }
        else args["artifactDirectory"] = root;
        string requestHash = CanonicalJson.Sha256(new JsonObject { ["operation"] = operation, ["arguments"] = args.DeepClone() });
        EngineeringMutationAdmission? record = null; string? lease = null; bool awaitingReply = false;
        try
        {
            // host: timing only (the worker records host-queue and worker-queue for a change_apply); never part of the admitted request.
            var host = new { queuedAtUtc = callQueuedAtUtc.ToString("O"), sentAtUtc = DateTime.UtcNow.ToString("O") };
            var begin = Node(await native.CallAsync("mutation_begin", new { operation, arguments = args, host }, token));
            lease = Text(begin, "leaseToken");
            var scope = begin["scope"]?.Deserialize<EngineeringMutationScope>(BridgeProtocol.Json)
                ?? throw new BridgeException("InvalidMutationScope", "Native adapter did not return its complete resource scope.");
            if (scope.Operation != operation) throw new BridgeException("InvalidMutationScope", "Native scope belongs to a different operation.");
            // mutation_begin went through the bridge, which first collected any finished interrupted request: settle from its reply.
            await SettleArrivedReplies();
            record = AwaitingReplyBusy(() => admissions.Acquire(scope, requestHash));
            // The committed intent now reserves every exact native-resolved resource before dispatch.
            var response = await native.CallAsync("mutation_dispatch", new { leaseToken = lease, scopeSha256 = scope.ScopeSha256, host = new { sentAtUtc = DateTime.UtcNow.ToString("O") } }, token);
            string directory = PackageStorage.Under(root, "mutation-responses/" + record.Id); Directory.CreateDirectory(directory);
            var proof = Save(directory, "returned.json", response);
            record = admissions.Returned(record.Id, record.Revision, proof);
            return response; // Preserve every existing legacy response field and shape.
        }
        catch (Exception error)
        {
            if (record is not null)
            {
                // Failure to retain diagnostics must still leave the already committed dispatchIntent owning its resources.
                try
                {
                    var current = admissions.Read(record.Id);
                    if (current.State == "dispatchIntent" && error is BridgeInterruptedException interrupted)
                    {
                        // A timeout or cancellation while the worker still runs the request on an intact pipe: the outcome is not
                        // unknown yet but pending. The intent keeps owning every resource, and the worker's own reply settles it
                        // (returned, or the failure rule below); a lost connection makes it outcomeUnknown. Never a replay.
                        TrackLateReply(record.Id, operation, interrupted);
                        awaitingReply = true;
                    }
                    else if (current.State == "dispatchIntent")
                    {
                        string directory = PackageStorage.Under(root, "mutation-responses/" + record.Id); Directory.CreateDirectory(directory);
                        var nativeDetails = (error as BridgeOperationException)?.Details;
                        // A live worker's structured change failure is a returned outcome: its journal (recovery_required etc.)
                        // drives change_restore. Transport loss, timeouts and unstructured errors stay unknown; simulation
                        // download and provisioning failures stay unknown on purpose (their storage needs reconciliation).
                        // A structured station-upload failure only read the instance and reports its retained destination;
                        // a structured upgrade failure only read its source and reports the owned copy it retains.
                        // A simulation download the worker refused before its claim (ticketState reusable, retrySafe) wrote nothing,
                        // so there is no storage to reconcile; holding it left every later download and project_save on the project
                        // refused with ResourceBusy (natively, 26 November 2026).
                        // A retrieve or copy that TIA stopped at its UMAC login only read the archive or saved source and wrote its
                        // new owned destination, which the failure reports; holding it would refuse the retry with the credential.
                        bool returned = error is BridgeOperationException failure && ReturnedFailure(operation, failure);
                        var proof = Save(directory, "failure.json", FailureProof(error, record.Id, returned));
                        if (returned) admissions.Returned(record.Id, current.Revision, proof);
                        else admissions.Unknown(record.Id, current.Revision, proof);
                    }
                }
                catch { /* The prior write-ahead intent still holds ownership; never mask the primary exception. */ }
                if (error is BridgeException bridgeError)
                {
                    var nativeDetails = (bridgeError as BridgeOperationException)?.Details;
                    var details = nativeDetails?.ValueKind == JsonValueKind.Object
                        ? JsonNode.Parse(nativeDetails.Value.GetRawText())!.AsObject()
                        : new JsonObject { ["nativeDetails"] = nativeDetails is null ? null : JsonNode.Parse(nativeDetails.Value.GetRawText()) };
                    details["mutationAdmission"] = new JsonObject
                    {
                        ["admissionId"] = record.Id,
                        ["statusTool"] = "engineering_operation_status",
                        ["automaticReplay"] = false
                    };
                    if (awaitingReply)
                    {
                        details["mutationAdmission"]!["state"] = "dispatchIntent";
                        details["mutationAdmission"]!["awaitingWorkerReply"] = true;
                        details["mutationAdmission"]!["next"] = "Do not reconcile or retry. The worker still runs this request; change_status progressOnly=true shows its progress. " +
                            "Its reply settles this admission when it finishes, without a further call; then read the outcome (for a change, change_status). Reconcile only if the admission ends outcomeUnknown.";
                    }
                    throw new BridgeOperationException(bridgeError.Code, bridgeError.Message, Element(details));
                }
            }
            throw;
        }
        finally
        {
            if (lease is not null) try { await native.CallAsync("mutation_end", new { leaseToken = lease }, CancellationToken.None); }
                catch { /* Native connection failure cannot release durable unknown ownership. */ }
        }
    }

    // A live worker's structured failure that is a returned outcome; see the rule at the failure record above.
    internal static bool ReturnedFailure(string operation, BridgeOperationException error) =>
        operation is "change_apply" or "change_restore" or "plc_station_upload" or "project_upgrade"
        || operation == "simulation_download" && SimulationDownloadWroteNothing(error.Details)
        || UmacLoginRefused(operation, error.Code);

    // Binds a later independent report check without persisting raw diagnostic text or credentials.
    private static object FailureProof(Exception error, string admissionId, bool returned, string? interruptedCode = null)
    {
        var nativeDetails = (error as BridgeOperationException)?.Details;
        string? nativeDetailsHash = nativeDetails is null ? null : CanonicalJson.Sha256(new JsonObject
        {
            ["details"] = JsonNode.Parse(nativeDetails.Value.GetRawText())
        });
        if (interruptedCode is null)
            return new
            {
                type = error.GetType().FullName,
                automaticReplay = false,
                nativeOutcome = returned ? "returnedFailure" : "unknown",
                admissionId,
                nativeErrorCode = (error as BridgeException)?.Code,
                nativeDetailsSha256 = nativeDetailsHash
            };
        return new
        {
            type = error.GetType().FullName,
            automaticReplay = false,
            nativeOutcome = returned ? "returnedFailure" : "unknown",
            admissionId,
            nativeErrorCode = (error as BridgeException)?.Code,
            nativeDetailsSha256 = nativeDetailsHash,
            // The dispatch call itself ended with this code; the outcome above comes from what followed on the same pipe.
            interruptedCode,
            lateReply = error is BridgeOperationException
        };
    }

    // A project_retrieve or project_copy refused at TIA's UMAC login (none given, or the stored one not accepted).
    public static bool UmacLoginRefused(string operation, string code) =>
        operation is "project_retrieve" or "project_copy" && code is "UmacCredentialRequired" or "UmacLoginFailed" or "UmacLoginRejected";

    // The worker's own verdict that a failed download never reached its claim: ticketState reusable with retrySafe true.
    internal static bool SimulationDownloadWroteNothing(JsonElement? details) =>
        details is { ValueKind: JsonValueKind.Object } d
        && d.TryGetProperty("ticketState", out var state) && state.ValueKind == JsonValueKind.String && state.GetString() == "reusable"
        && d.TryGetProperty("retrySafe", out var safe) && safe.ValueKind == JsonValueKind.True;
}
