using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.EngineeringJobs;

namespace TiaMcp.Core.WatchTables;

/// <summary>Settles a mutation admission from the worker's own late reply. A dispatch whose bridge call timed out or was cancelled
/// keeps running in the worker; while the pipe stays intact its reply still arrives and is exactly the outcome an in-time reply
/// would have recorded. Until then the admission stays dispatchIntent and owns its resources (a Host that dies leaves it so, and
/// engineering_admission_reconcile handles it as before). The reply settles it as an in-time reply would: returned, or a
/// structured failure under the same rule; a connection lost first makes it outcomeUnknown. Nothing is sent or replayed.</summary>
public sealed partial class WatchTableDispatcher
{
    private readonly object lateGate = new();
    private readonly Dictionary<string, (Task<JsonElement> Reply, Task Settlement)> lateReplies = new(StringComparer.Ordinal);

    private void TrackLateReply(string admissionId, string operation, BridgeInterruptedException interrupted)
    {
        var settlement = SettleLateReply(admissionId, operation, interrupted);
        lock (lateGate) lateReplies[admissionId] = (interrupted.LateReply, settlement);
    }

    /// <summary>Waits for the settlements whose reply has arrived; a reply still awaited is left pending.</summary>
    private async Task SettleArrivedReplies()
    {
        Task[] arrived;
        lock (lateGate)
        {
            foreach (string done in lateReplies.Where(e => e.Value.Settlement.IsCompleted).Select(e => e.Key).ToArray()) lateReplies.Remove(done);
            arrived = lateReplies.Values.Where(e => e.Reply.IsCompleted).Select(e => e.Settlement).ToArray();
        }
        if (arrived.Length > 0) await Task.WhenAll(arrived).ConfigureAwait(false);
    }

    /// <summary>Admissions whose interrupted dispatch the worker still runs.</summary>
    private string[] AwaitingReplies()
    {
        lock (lateGate) return lateReplies.Where(e => !e.Value.Reply.IsCompleted).Select(e => e.Key).ToArray();
    }

    // SettleArrivedReplies never faults: every failure leaves the intent held and is logged.
    private async Task SettleLateReply(string admissionId, string operation, BridgeInterruptedException interrupted)
    {
        JsonElement? reply = null; Exception? failure = null;
        try { reply = await interrupted.LateReply.ConfigureAwait(false); }
        catch (Exception error) { failure = error; }
        string outcome;
        try
        {
            var admissions = new EngineeringMutationAdmissionStore(root);
            var current = admissions.Read(admissionId);
            // A reconciliation that won the race already resolved it; its evidence stands.
            if (current.State != "dispatchIntent") outcome = "alreadyResolved:" + current.State;
            else
            {
                string directory = PackageStorage.Under(root, "mutation-responses/" + admissionId); Directory.CreateDirectory(directory);
                if (reply is { } response)
                {
                    admissions.Returned(admissionId, current.Revision, Save(directory, "returned.json", response));
                    outcome = "returned";
                }
                else
                {
                    bool returned = failure is BridgeOperationException structured && ReturnedFailure(operation, structured);
                    var proof = Save(directory, "failure.json", FailureProof(failure!, admissionId, returned, interrupted.Code));
                    outcome = (returned ? admissions.Returned(admissionId, current.Revision, proof) : admissions.Unknown(admissionId, current.Revision, proof)).State;
                }
            }
        }
        catch (Exception error) { outcome = "held:" + ((error as BridgeException)?.Code ?? error.GetType().Name); }
        Console.Error.WriteLine(JsonSerializer.Serialize(new
        {
            admissionLateSettlement = new
            {
                admissionId,
                operation,
                interruptedCode = interrupted.Code,
                reply = reply is not null ? "result" : failure is BridgeOperationException ? "structuredFailure" : "lost",
                errorCode = (failure as BridgeException)?.Code,
                outcome
            }
        }, BridgeProtocol.Json));
    }

    // A ResourceBusy whose owner is an interrupted dispatch the worker still runs says so: wait, do not reconcile.
    private T AwaitingReplyBusy<T>(Func<T> admit)
    {
        try { return admit(); }
        catch (BridgeOperationException error) when (error.Code == "ResourceBusy" && error.Details is { ValueKind: JsonValueKind.Object } raw)
        {
            var details = JsonNode.Parse(raw.GetRawText())!.AsObject();
            var blocking = (details["blockingAdmissionIds"] as JsonArray)?.Select(x => x?.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];
            string[] awaiting = AwaitingReplies().Where(blocking.Contains).ToArray();
            if (awaiting.Length == 0) throw;
            details["awaitingWorkerReplyAdmissionIds"] = new JsonArray(awaiting.Select(id => (JsonNode)id).ToArray());
            details["awaitingWorkerReplyNote"] = "The worker still runs the interrupted request that holds this resource. Wait for it (change_status progressOnly=true); " +
                "its reply settles the admission. Do not reconcile or retry while it runs.";
            throw new BridgeOperationException(error.Code, error.Message, JsonSerializer.SerializeToElement(details, BridgeProtocol.Json));
        }
    }

    private void AwaitingReplyBusy(Action admit) => AwaitingReplyBusy(() => { admit(); return true; });

    private async Task<JsonElement> ReadEngineeringStatusAsync(string id)
    {
        await SettleArrivedReplies();
        JsonElement status = ReadEngineeringStatus(id);
        if (!AwaitingReplies().Contains(id, StringComparer.Ordinal)) return status;
        var node = JsonNode.Parse(status.GetRawText())!.AsObject();
        node["awaitingWorkerReply"] = true;
        return Element(node);
    }
}
