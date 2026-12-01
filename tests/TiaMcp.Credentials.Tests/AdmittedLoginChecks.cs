using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Newtonsoft.Json.Linq;
using TiaMcp.Core;
using TiaMcp.Core.EngineeringJobs;
using TiaMcp.Core.Security;
using TiaMcp.Core.WatchTables;
using TiaMcp.Host;
using RoutedCredentials = TiaMcp.Openness.V21.RoutedCredentials;
using WorkerError = TiaMcp.Openness.V21.BridgeException;

/// <summary>The UMAC login of project_retrieve and project_copy (docs/reference/protected-credentials.md#retrieve-and-copy-umac-route):
/// the worker names one slot bound to the exact source at mutation_begin, the Host checks and seals it to the lease, and the worker
/// half opens it only for that lease, operation, source and user; against the real dispatcher, admission store and current-user DPAPI.</summary>
internal static class AdmittedLoginChecks
{
    private const string Lease = "0123456789abcdef0123456789abcdef";

    internal static void Run(string output, Action<bool, string> check)
    {
        Directory.CreateDirectory(output);
        string root = Path.Combine(output, "artifacts"); Directory.CreateDirectory(root);
        var vault = new CredentialVault(Path.Combine(output, "default"));
        string archive = Path.GetFullPath(Path.Combine(output, "archives", "Protected.zap21"));
        string source = Path.GetFullPath(Path.Combine(output, "Protected", "Protected.ap21"));
        string password = "SYNTHETIC-RETRIEVE-" + Guid.NewGuid().ToString("N") + "-Ω";
        var archiveLogin = vault.Create(CredentialRoute.ProjectLoginBinding(archive, "Engineer", "project"), Encoding.UTF8.GetBytes(password));
        var sourceLogin = vault.Create(CredentialRoute.ProjectLoginBinding(source, "Engineer", "project"), Encoding.UTF8.GetBytes(password));
        JsonElement Reference(CredentialStatus status) => JsonSerializer.SerializeToElement(status.Reference, BridgeProtocol.Json);
        object Retrieve(CredentialStatus? status, string user = "Engineer", string type = "project") => new
        {
            archivePath = archive, expectedSha256 = new string('a', 64),
            umac = new { userName = user, userType = type, vaultName = (string?)null, reference = status is null ? (JsonElement?)null : Reference(status) },
        };
        (AdmittedNative Native, BridgeException? Error, JsonElement? Result) Call(string operation, object arguments, AdmittedNative? native = null)
        {
            native ??= new AdmittedNative(operation, operation == "project_retrieve" ? archive : source);
            var dispatcher = new WatchTableDispatcher(new CredentialRoute(native, name => new CredentialVault(Path.Combine(output, name))), root);
            try { return (native, null, dispatcher.CallAsync(operation, arguments).GetAwaiter().GetResult()); }
            catch (BridgeException error) { return (native, error, null); }
        }

        // The worker parses the caller's login: a user and type, optionally a vault and a reference, never a password.
        var parsed = RoutedCredentials.ParseUmacRequest(JObject.Parse(JsonSerializer.Serialize(new { userName = "Engineer", userType = "global", vaultName = (string?)null, reference = (object?)null })));
        check(parsed!.UserName == "Engineer" && parsed.UserType == "global" && parsed.Reference is null && parsed.VaultName is null && RoutedCredentials.ParseUmacRequest(null) is null,
            "A login without a reference parses as a request for the binding only");
        string Parse(object umac)
        {
            try { RoutedCredentials.ParseUmacRequest(JObject.Parse(JsonSerializer.Serialize(umac))); return "parsed"; }
            catch (WorkerError error) { return error.Code; }
        }
        check(Parse(new { userName = "Engineer", userType = "project", password = "x" }) == "CredentialInputInvalid" && Parse(new { userName = "Engineer", userType = "admin" }) == "CredentialInputInvalid" &&
              Parse(new { userName = "", userType = "project" }) == "CredentialInputInvalid" && Parse(new { userName = "Engineer", userType = "project", reference = "plaintext" }) == "CredentialInputInvalid",
            "A login with a password field, an unknown type, no user or a plaintext reference is refused");
        var slots = RoutedCredentials.UmacSlots(RoutedCredentials.ParseUmacRequest(JObject.Parse(JsonSerializer.Serialize(new { userName = "Engineer", userType = "project", reference = Reference(archiveLogin) })))!, archive);
        var slotBinding = JsonSerializer.Deserialize<CredentialBinding>(slots[0]!["binding"]!.ToString(), BridgeProtocol.Json)!;
        check(slots.Count == 1 && (string?)slots[0]!["slot"] == RoutedCredentials.UmacSlot && ProtectedCredentialGuard.BindingHash(slotBinding) == archiveLogin.Reference.BindingSha256,
            "The worker names one umacPassword slot whose binding is the Host's binding of the exact archive path");

        // Round trip through the real dispatcher: sealed at begin, carried only by the dispatch, opened by the worker half.
        var retrieved = Call("project_retrieve", Retrieve(archiveLogin));
        check(retrieved.Error is null && retrieved.Native.Opened == password && retrieved.Native.Calls.SequenceEqual(["mutation_begin", "mutation_dispatch", "mutation_end"]),
            "project_retrieve with a matching reference hands the worker the password for the exact archive at dispatch");
        check(!retrieved.Native.Frames.Any(frame => Leaks(frame, password)) && !retrieved.Native.Frames[0].Contains("envelope", StringComparison.Ordinal),
            "No bridge frame carries the plaintext, and mutation_begin (whose arguments are hashed into the admission) carries no envelope");
        var copied = Call("project_copy", new { projectName = "Protected", umac = new { userName = "Engineer", userType = "project", reference = Reference(sourceLogin) } });
        check(copied.Error is null && copied.Native.Opened == password, "project_copy takes the credential bound to the copied project's path, the one project_open used");

        // The envelope opens only for its own lease, operation, source and user.
        var request = RoutedCredentials.ParseUmacRequest(JObject.Parse(JsonSerializer.Serialize(new { userName = "Engineer", userType = "project", reference = Reference(archiveLogin) })))!;
        string Opened(string lease = Lease, string operation = "project_retrieve", string? path = null, string user = "Engineer")
        {
            var routed = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [RoutedCredentials.UmacSlot] = (byte[])retrieved.Native.Envelope!.Clone() };
            var who = new RoutedCredentials.UmacRequest { UserName = user, UserType = "project", Reference = request.Reference };
            try { using SecureString secure = RoutedCredentials.OpenAdmittedUmac(slots, routed, lease, operation, path ?? archive, who); return new NetworkCredential(string.Empty, secure).Password; }
            catch (WorkerError error) { return error.Code; }
        }
        check(Opened() == password, "The envelope opens for the exact lease, operation, archive and user");
        check(Opened(lease: new string('1', 32)) == "CredentialContextMismatch" && Opened(operation: "project_copy") == "CredentialContextMismatch" &&
              Opened(path: source) == "CredentialContextMismatch" && Opened(user: "Admin") == "CredentialContextMismatch",
            "It does not open for another lease, operation, source or user");
        try { RoutedCredentials.OpenAdmittedUmac(slots, null, null, "project_retrieve", archive, request); check(false, "unreachable"); }
        catch (WorkerError error) { check(error.Code == "CredentialRequired", "A retrieve outside an admitted dispatch has no envelope and refuses as CredentialRequired"); }

        // Refusals before admission name the binding to store and how, never ask for the password.
        var mismatch = Call("project_retrieve", Retrieve(sourceLogin));
        check(mismatch.Error?.Code == "CredentialContextMismatch" && mismatch.Native.Calls.SequenceEqual(["mutation_begin", "mutation_end"]),
            "A reference bound to another path refuses at mutation_begin; the lease is released and nothing is dispatched");
        var mismatchDetails = Details(mismatch.Error);
        check((string?)mismatchDetails?["expectedBinding"]?["resource"]?["authority"] == archive && (string?)mismatchDetails?["expectedBindingSha256"] == archiveLogin.Reference.BindingSha256 &&
              Guided(mismatchDetails, "project_retrieve"), "The mismatch names the archive binding, its hash and the local CLI steps");
        check(new EngineeringMutationAdmissionStore(root).List("project_retrieve").Count == 1, "A refused credential writes no admission record");
        var preview = Call("project_retrieve", Retrieve(null));
        var previewDetails = Details(preview.Error);
        check(preview.Error?.Code == "UmacCredentialRequired" && preview.Native.Calls.SequenceEqual(["mutation_begin"]) &&
              (string?)previewDetails?["expectedBinding"]?["resource"]?["resourceId"] == "Engineer" && Guided(previewDetails, "project_retrieve"),
            "umacUserName without umacCredential returns the exact binding and the CLI command before admission");
        var unsealed = Call("project_retrieve", Retrieve(archiveLogin), new AdmittedNative("project_retrieve", archive) { NameNoSlot = true });
        check(unsealed.Error?.Code == "CredentialRouteInvalid" && unsealed.Native.Calls.SequenceEqual(["mutation_begin", "mutation_end"]),
            "A worker that names no slot for a given reference is refused; the login is never dispatched unsealed");
        var moved = Call("project_retrieve", Retrieve(archiveLogin), new AdmittedNative("project_retrieve", source));
        check(moved.Error?.Code == "CredentialRouteInvalid" && moved.Native.Calls.SequenceEqual(["mutation_begin", "mutation_end"]),
            "A slot bound to anything but the archive argument is refused before any secret is read");
        var missing = archiveLogin with { Reference = archiveLogin.Reference with { CredentialId = Guid.NewGuid().ToString("N") } };
        var unavailable = Call("project_retrieve", Retrieve(missing));
        check(unavailable.Error?.Code == "CredentialUnavailable" && Guided(Details(unavailable.Error), "project_retrieve") &&
              (string?)Details(unavailable.Error)?["expectedBinding"]?["resource"]?["authority"] == archive,
            "CredentialUnavailable names the binding to store again and the CLI command");

        // TIA's login refusal after dispatch is a returned outcome: the retry with the credential is not held as ResourceBusy.
        var refused = Call("project_retrieve", new { archivePath = archive, expectedSha256 = new string('a', 64) }, new AdmittedNative("project_retrieve", archive) { RefuseLogin = true });
        var refusedDetails = Details(refused.Error);
        string admission = (string?)refusedDetails?["mutationAdmission"]?["admissionId"] ?? "";
        check(refused.Error?.Code == "UmacCredentialRequired" && new EngineeringMutationAdmissionStore(root).Read(admission).State == "returned",
            "A retrieve that TIA stopped at its UMAC login releases its admission (returned, not outcomeUnknown)");
        check(refusedDetails?["bindingTemplate"] is JsonObject && refusedDetails["credentialGuidance"]?["steps"]?[1]?.GetValue<string>().Contains("umacUserName and umacUserType", StringComparison.Ordinal) == true,
            "Without a user the refusal carries a binding template and says to ask for the user name only");
        var retry = Call("project_retrieve", Retrieve(archiveLogin));
        check(retry.Error is null && retry.Native.Opened == password, "The retry with the credential is admitted and succeeds");
        var failed = Call("project_retrieve", new { archivePath = archive, expectedSha256 = new string('a', 64) }, new AdmittedNative("project_retrieve", archive) { FailCode = "ArchiveRetrieveFailed" });
        string held = (string?)Details(failed.Error)?["mutationAdmission"]?["admissionId"] ?? "";
        check(new EngineeringMutationAdmissionStore(root).Read(held).State == "outcomeUnknown", "Any other retrieve failure stays unknown for reconciliation, as before");
        check(WatchTableDispatcher.UmacLoginRefused("project_copy", "UmacLoginFailed") && !WatchTableDispatcher.UmacLoginRefused("change_apply", "UmacLoginFailed") &&
              !WatchTableDispatcher.UmacLoginRefused("project_retrieve", "ArchiveRetrieveFailed"), "Only a retrieve or copy refused at its UMAC login counts as returned");
    }

    private static JsonObject? Details(BridgeException? error) => (error as BridgeOperationException)?.Details is { ValueKind: JsonValueKind.Object } details ? JsonNode.Parse(details.GetRawText())!.AsObject() : null;

    // Credential guidance: never in chat, the exact CLI command and the tool to call again.
    private static bool Guided(JsonObject? details, string tool) => details?["credentialGuidance"] is JsonObject guidance &&
        guidance["neverInChat"]!.GetValue<string>() == CredentialGuidance.NeverInChat && guidance["command"]!.GetValue<string>().Contains("--credential-store create --binding binding.json", StringComparison.Ordinal) &&
        guidance["steps"]!.AsArray().Any(step => step!.GetValue<string>().Contains(tool, StringComparison.Ordinal));

    private static bool Leaks(string frame, string password)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(frame);
        return bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(password)) >= 0 || bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(password)))) >= 0;
    }

    /// <summary>A fake V21 worker whose begin and dispatch run the real worker half for one UMAC retrieve or copy.</summary>
    private sealed class AdmittedNative(string operation, string source) : IBridgeClient
    {
        internal List<string> Calls { get; } = [];
        internal List<string> Frames { get; } = [];
        internal string? Opened;
        internal byte[]? Envelope;
        internal bool NameNoSlot, RefuseLogin;
        internal string? FailCode;
        private RoutedCredentials.UmacRequest? login;
        private JArray? slots;

        public Task<JsonElement> CallAsync(string name, object? arguments = null, CancellationToken cancellationToken = default)
        {
            Calls.Add(name); Frames.Add(BridgeProtocol.EncodeRequest("fixture", name, arguments));
            var args = JObject.Parse(JsonSerializer.Serialize(arguments, BridgeProtocol.Json));
            JsonNode value;
            if (name == "mutation_begin")
            {
                var scope = new EngineeringMutationScope(operation, new('b', 64), new('c', 64), "worker-a", new('d', 64), 123, new('f', 64),
                    [new("workspace", source, "readCheckpoint"), new("project", Path.Combine(Path.GetDirectoryName(source)!, "r_" + Guid.NewGuid().ToString("N")[..12]), "createNewDestination")]);
                login = RoutedCredentials.ParseUmacRequest(args["arguments"]!["umac"]);
                if (login is not null && login.Reference is null)
                    throw new BridgeOperationException("UmacCredentialRequired", "No umacCredential was given.", Element(RoutedCredentials.UmacRoute(operation, source, login.UserName, login.UserType)));
                value = new JsonObject { ["leaseToken"] = Lease, ["scope"] = JsonSerializer.SerializeToNode(scope, BridgeProtocol.Json) };
                if (login is not null && !NameNoSlot) value["credentials"] = JsonNode.Parse((slots = RoutedCredentials.UmacSlots(login, source)).ToString());
            }
            else if (name == "mutation_dispatch")
            {
                if (RefuseLogin)
                {
                    var details = RoutedCredentials.UmacRoute(operation, source, null, null); details["retrieved"] = false;
                    throw new BridgeOperationException("UmacCredentialRequired", "TIA did not open the retrieved project: it is UMAC-protected.", Element(details));
                }
                if (FailCode is not null) throw new BridgeOperationException(FailCode, "Native retrieve failed.", JsonSerializer.SerializeToElement(new { retrieved = false }));
                if (login is not null)
                {
                    var accepted = RoutedCredentials.Accept(args["credentials"], slots);
                    Envelope = (byte[])accepted[RoutedCredentials.UmacSlot].Clone();
                    using (var secure = RoutedCredentials.OpenAdmittedUmac(slots!, accepted, args.Value<string>("leaseToken"), operation, source, login))
                        Opened = new NetworkCredential(string.Empty, secure).Password;
                    RoutedCredentials.Clear(accepted);
                }
                value = new JsonObject { ["retrieved"] = true };
            }
            else if (name == "mutation_end") value = new JsonObject { ["released"] = true };
            else throw new Exception("Unadmitted native operation: " + name);
            return Task.FromResult(JsonSerializer.SerializeToElement(value, BridgeProtocol.Json));
        }

        private static JsonElement Element(JObject details) => JsonDocument.Parse(details.ToString()).RootElement.Clone();
    }
}
