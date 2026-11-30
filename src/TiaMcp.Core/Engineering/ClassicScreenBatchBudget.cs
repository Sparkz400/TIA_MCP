using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Core.Engineering;

/// <summary>Sizes a hmi_classic_screen_edit batch against the bridge request before anything is sent. The Host inlines every
/// member's XML into the one change_prepare request, which <see cref="BridgeProtocol.MaxRequestBytes"/> bounds; a batch above
/// it is refused here with the members' request sizes and an ordered split into batches that fit.</summary>
public static class ClassicScreenBatchBudget
{
    /// <summary>Request bytes kept for everything around the payload: envelope, kind, project and PLC selectors, intent.</summary>
    public const int ReservedBytes = 64 * 1024;
    public const int MaxMembers = 8;
    public static long PayloadBudget => BridgeProtocol.MaxRequestBytes - ReservedBytes;

    /// <summary>Refuses a resolved screen payload (members carry inline xml) whose request would exceed the budget.</summary>
    public static void Require(JsonObject payload)
    {
        long total = BridgeProtocol.RequestBytes(payload);
        if (total <= PayloadBudget) return;
        var members = new List<JsonObject> { new() { ["target"] = payload["target"]?.DeepClone(), ["xml"] = payload["xml"]?.DeepClone() } };
        if (payload["additionalScreens"] is JsonArray extra) members.AddRange(extra.OfType<JsonObject>());
        var sizes = members.Select(m => BridgeProtocol.RequestBytes(m)).ToArray();
        // The rest of the payload (operation, expectedContentHash, inputReference, ...) goes into every split change too.
        long shared = Math.Max(0, total - sizes.Sum());
        var groups = Split(sizes, Math.Max(1, PayloadBudget - shared));
        string plan = string.Join("; ", groups.Select(g => g.Count == 1 ? "screen " + (g[0] + 1) : "screens " + (g[0] + 1) + "-" + (g[^1] + 1)));
        bool single = groups.Any(g => g.Count == 1 && sizes[g[0]] > PayloadBudget);
        var details = new JsonObject
        {
            ["requestBytes"] = total,
            ["payloadBudgetBytes"] = PayloadBudget,
            ["maxRequestBytes"] = BridgeProtocol.MaxRequestBytes,
            ["memberRequestBytes"] = new JsonArray(sizes.Select(s => (JsonNode)JsonValue.Create(s)).ToArray()),
            ["suggestedBatches"] = new JsonArray(groups.Select(g => (JsonNode)new JsonArray(g.Select(i => (JsonNode)JsonValue.Create(i + 1)).ToArray())).ToArray()),
            ["memberNumbering"] = "1 is payload.target; 2 and later follow additionalScreens in order.",
        };
        string advice = groups.Count == 1
            ? "The screen does not fit the request on its own and cannot be prepared this way."
            : (single ? "At least one screen does not fit the request on its own and cannot be prepared this way; the others can. " : "") +
              $"Prepare it as {groups.Count} changes, in this order: {plan}. Each change has its own checkpoint, compile pair and recovery.";
        throw new BridgeOperationException("ScreenBatchTooLarge",
            $"The screen batch takes {Mib(total)} of the {Mib(BridgeProtocol.MaxRequestBytes)} bridge request ({Mib(PayloadBudget)} for the payload). Nothing was prepared. " + advice,
            JsonSerializer.SerializeToElement(details, BridgeProtocol.Json));
    }

    /// <summary>Consecutive groups, in member order, each within the budget and at most <see cref="MaxMembers"/> members.
    /// A member above the budget on its own gets a group of its own.</summary>
    public static IReadOnlyList<IReadOnlyList<int>> Split(IReadOnlyList<long> memberBytes, long budget)
    {
        ArgumentNullException.ThrowIfNull(memberBytes);
        if (budget <= 0) throw new ArgumentOutOfRangeException(nameof(budget));
        var groups = new List<IReadOnlyList<int>>();
        var current = new List<int>();
        long used = 0;
        for (int i = 0; i < memberBytes.Count; i++)
        {
            if (memberBytes[i] < 0) throw new ArgumentOutOfRangeException(nameof(memberBytes));
            if (current.Count > 0 && (used + memberBytes[i] > budget || current.Count == MaxMembers))
            {
                groups.Add(current);
                current = [];
                used = 0;
            }
            current.Add(i);
            used += memberBytes[i];
        }
        if (current.Count > 0) groups.Add(current);
        return groups;
    }

    private static string Mib(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " MiB";
}
