using System.Text.Json;
using TiaMcp.Core;
using TiaMcp.Host;

// Host-side safety write gate: safetyAcknowledged is a client flag, so only --enable-safety-changes admits a safety change_prepare.
internal static class SafetyChangeChecks
{
    private sealed class CountingBridge : IBridgeClient
    {
        public int Calls;
        public Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(JsonSerializer.SerializeToElement(new { state = "prepared" }));
        }
    }

    internal static async Task Run(Action<bool, string> check)
    {
        HostOptions Options(params string[] args) => HostOptions.Parse(args);
        async Task<(string? Code, int Calls)> Prepare(HostOptions options, string kind, string payload)
        {
            using var body = JsonDocument.Parse(payload);
            var bridge = new CountingBridge();
            var result = await new TiaTools(bridge, options).ChangePrepare(kind, body.RootElement, default);
            var content = result.StructuredContent;
            string? code = content is { } json && json.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null;
            return (code, bridge.Calls);
        }
        var off = Options(); var on = Options("--enable-safety-changes");
        check(off.ChangeArchiveRetentionDays == null && Options("--change-archive-retention-days", "30").ChangeArchiveRetentionDays == 30,
              "change archive retention is off by default and takes a day count");
        foreach (var bad in new[] { new[] { "--change-archive-retention-days", "0" }, new[] { "--change-archive-retention-days", "-5" }, new[] { "--change-archive-retention-days", "x" },
                     new[] { "--change-archive-retention-days", "3651" }, new[] { "--change-archive-retention-days", "30", "--change-archive-retention-days", "30" } })
        {
            bool refused = false;
            try { Options(bad); } catch (ArgumentException) { refused = true; }
            check(refused, "change archive retention refuses " + string.Join(" ", bad));
        }
        foreach (var kind in new[] { "safety_import_xml", "safety_fparameter_set", "safety_drive_tags", "safety_fio_status_block_generate" })
        {
            var refused = await Prepare(off, kind, """{"safetyAcknowledged":true}""");
            check(refused == ("SafetyChangesDisabled", 0), kind + " is refused without the launch option and never reaches the worker (" + refused + ")");
            var admitted = await Prepare(on, kind, """{"safetyAcknowledged":true}""");
            check(admitted.Code != "SafetyChangesDisabled" && admitted.Calls == 1, kind + " is prepared with --enable-safety-changes");
        }
        // The drive Safety Integrated checksum recalculation carries no safetyAcknowledged; the kind alone is gated (#353).
        var checksum = await Prepare(off, "drive_safety_checksum_recalculate", """{"hardwarePath":"/p/S210/items/Drive","driveObjectNumber":2}""");
        check(checksum == ("SafetyChangesDisabled", 0), "drive_safety_checksum_recalculate is refused without the launch option and never reaches the worker (" + checksum + ")");
        var checksumAdmitted = await Prepare(on, "drive_safety_checksum_recalculate", """{"hardwarePath":"/p/S210/items/Drive","driveObjectNumber":2}""");
        check(checksumAdmitted.Code != "SafetyChangesDisabled" && checksumAdmitted.Calls == 1, "drive_safety_checksum_recalculate is prepared with --enable-safety-changes");
        var rename = await Prepare(off, "tag_set", """{"memberName":"A","safetyAcknowledged":true}""");
        check(rename == ("SafetyChangesDisabled", 0), "A safety tag rename is refused without the launch option");
        var moduleAddress = await Prepare(off, "hardware_address_set", """{"hardwarePath":"/p/FDQ","ioType":"Output","oldStartAddress":0,"startAddress":340,"safetyAcknowledged":true}""");
        check(moduleAddress == ("SafetyChangesDisabled", 0), "An F-module address change is refused without the launch option");
        var statusBlock = await Prepare(off, "safety_fio_status_block_generate", """{"runtimeGroupName":"RTG1"}""");
        check(statusBlock == ("SafetyChangesDisabled", 0), "safety_fio_status_block_generate is refused without the launch option even without the flag");
        // F-block changes through the ordinary block kinds are asked for with safetyAcknowledged and gated the same way.
        foreach (var kind in new[] { "graphical_operand_set", "graphical_network_patch", "graphical_network_insert", "call_parameter_set", "block_import_xml", "block_delete" })
        {
            var refused = await Prepare(off, kind, """{"blockName":"F_Main","safetyAcknowledged":true}""");
            check(refused == ("SafetyChangesDisabled", 0), "An F-block " + kind + " is refused without the launch option and never reaches the worker (" + refused + ")");
            var admitted = await Prepare(on, kind, """{"blockName":"F_Main","safetyAcknowledged":true}""");
            check(admitted.Code != "SafetyChangesDisabled" && admitted.Calls == 1, "An F-block " + kind + " is prepared with --enable-safety-changes");
            var standard = await Prepare(off, kind, """{"blockName":"FB_Std"}""");
            check(standard.Calls == 1 && standard.Code != "SafetyChangesDisabled", "A standard " + kind + " is not a safety write");
        }
        // A false or misplaced flag is still a safety write here; the worker refuses what does not apply (SafetyEditRules.Requested).
        check(await Prepare(off, "block_rename", """{"blockName":"A","newName":"B","safetyAcknowledged":false}""") == ("SafetyChangesDisabled", 0), "Any payload with safetyAcknowledged is gated, whatever its value or kind");
        var plain = await Prepare(off, "tag_set", """{"memberName":"A"}""");
        check(plain.Calls == 1 && plain.Code != "SafetyChangesDisabled", "An ordinary tag_set is not a safety write");
    }
}
