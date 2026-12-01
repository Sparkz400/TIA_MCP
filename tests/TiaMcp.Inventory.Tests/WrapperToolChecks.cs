using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.Core;
using TiaMcp.Host;

/// <summary>review_list (kind composite_engineering) and drive_inventory wrappers: defaults, bounds and what reaches the bridge.</summary>
internal static class WrapperToolChecks
{
    private static string? Code(CallToolResult result) =>
        result.StructuredContent is { ValueKind: JsonValueKind.Object } json && json.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null;

    internal static async Task Run(Action<bool, string> check, string artifacts)
    {
        var options = new HostOptions("", artifacts, null, 60, false, "", null);

        // review_list kind composite_engineering (formerly composite_engineering_list) is an offline store read: it never calls the worker.
        var reject = new RejectBridge();
        var review = new ReviewRecordTools(reject, options);
        var empty = await review.List("composite_engineering");
        check(empty.IsError != true && empty.StructuredContent!.Value.GetProperty("rows").GetArrayLength() == 0 && empty.StructuredContent.Value.GetProperty("total").GetInt32() == 0 &&
            empty.StructuredContent.Value.GetProperty("nextOffset").ValueKind == JsonValueKind.Null && !empty.StructuredContent.Value.GetProperty("nativeQualified").GetBoolean(),
            "review_list composite_engineering of an empty store returns no rows, no next offset and no native qualification");
        check((await review.List("composite_engineering", 0, 1)).IsError != true && (await review.List("composite_engineering", 0, 100)).IsError != true,
            "review_list composite_engineering accepts 1 and 100 records");
        foreach (var (offset, count) in new[] { (0, 0), (0, 101), (0, -1), (-1, 20), (1, 20), (int.MaxValue, 1) })
            check(Code(await review.List("composite_engineering", offset, count)) == "CompositePageLimit", $"review_list composite_engineering refuses offset {offset}, count {count}");
        check(Code(await review.List("composite_engineering", recordType: "review")) == "InvalidRequest", "review_list composite_engineering refuses a recordType");
        check(reject.Calls == 0, "review_list composite_engineering never calls the worker");

        // drive_inventory: the project selection and the fixed read bounds reach the worker; a worker refusal is a coded error.
        var calls = new List<(string Operation, JsonObject Arguments)>();
        var bridge = new FakeBridge((operation, arguments) =>
        {
            calls.Add((operation, (JsonObject)((JsonObject)arguments!).DeepClone()));
            if (operation == "project_inventory") throw new BridgeOperationException("NoProjectOpen", "No project is open.");
            return JsonDocument.Parse("""{"drives":[],"completeness":{"scopeComplete":true,"truncated":false},"warnings":[]}""").RootElement;
        });
        var tools = new TiaTools(bridge, options);
        var refused = await tools.DriveInventoryRead(CancellationToken.None, "Project1");
        check(refused.IsError == true && Code(refused) == "NoProjectOpen", "drive_inventory returns a worker refusal as a coded error");
        check(calls.Count == 2 && calls[0].Operation == "drive_observe" && calls[0].Arguments["projectName"]!.GetValue<string>() == "Project1" && calls[0].Arguments["maxItems"]!.GetValue<int>() == 2000 &&
            calls[0].Arguments["parameterNumbers"]!.ToJsonString() == "[1]" && calls[0].Arguments["includeComponents"]!.GetValue<bool>() == false
            && calls[0].Arguments["includeReadParameters"]!.GetValue<bool>() == false && calls[0].Arguments.Count == 5, "drive_inventory reads the drives of the named project with its fixed bounds, without component probes or a ReadParameters pass");
        check(calls[1].Operation == "project_inventory" && calls[1].Arguments["projectName"]!.GetValue<string>() == "Project1" && calls[1].Arguments["maxItems"]!.GetValue<int>() == 2000,
            "drive_inventory reads the inventory of the same project");
        calls.Clear();
        await tools.DriveInventoryRead(CancellationToken.None);
        check(calls.Count == 2 && calls.All(call => call.Arguments.ContainsKey("projectName") && call.Arguments["projectName"] is null), "drive_inventory leaves the project unset by default");

        await CaxSearch(check, options, artifacts);
    }

    // cax_export itemName/attributeQuery: the Host searches the AML the worker wrote, also beside a CaxExportFailed refusal.
    private static async Task CaxSearch(Action<bool, string> check, HostOptions options, string artifacts)
    {
        string exports = Path.Combine(artifacts, "exports"); Directory.CreateDirectory(exports);
        string aml = Path.Combine(exports, "cax-search.aml");
        File.WriteAllText(aml, """
            <CAEXFile xmlns="http://www.dke.de/CAEX" SchemaVersion="3.0" FileName="s.aml"><InstanceHierarchy Name="P">
            <InternalElement Name="Station" ID="s"><InternalElement Name="TM ServoDrive_1" ID="m">
            <Attribute Name="p0305" Unit="A"><Value>1.5</Value></Attribute></InternalElement></InternalElement></InstanceHierarchy></CAEXFile>
            """);
        string sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(aml)));
        var artifact = new JsonObject { ["path"] = aml, ["sha256"] = sha };
        int calls = 0; bool fail = false;
        var tools = new TiaTools(new FakeBridge((operation, arguments) =>
        {
            calls++;
            var payload = new JsonObject { ["artifact"] = artifact.DeepClone(), ["transferResult"] = new JsonObject { ["state"] = fail ? "Error" : "Success" } };
            if (fail) throw new BridgeOperationException("CaxExportFailed", "CAx export reported errors.", JsonSerializer.SerializeToElement(payload));
            return JsonSerializer.SerializeToElement(payload);
        }), options);
        var found = await tools.CaxExport(CancellationToken.None, "/projects/P/ungrouped/Station", itemName: "tm servodrive_1");
        var rows = found.StructuredContent!.Value.GetProperty("itemAttributes");
        check(found.IsError != true && rows.GetProperty("matchKind").GetString() == "exact"
            && rows.GetProperty("elements")[0].GetProperty("attributes")[0].GetProperty("value").GetString() == "1.5", "cax_export returns the attributes of the item it searched for");
        fail = true;
        var refused = await tools.CaxExport(CancellationToken.None, "/projects/P/ungrouped/Station", attributeQuery: "p0305");
        check(refused.IsError == true && Code(refused) == "CaxExportFailed"
            && refused.StructuredContent!.Value.GetProperty("error").GetProperty("details").GetProperty("itemAttributes").GetProperty("attributesMatched").GetInt32() == 1,
            "a CaxExportFailed export that wrote the AML keeps its refusal and is searched too");
        int before = calls;
        check(Code(await tools.CaxExport(CancellationToken.None, itemName: " ")) == "InvalidRequest" && Code(await tools.CaxExport(CancellationToken.None, itemName: "x", maxAttributes: 0)) == "InvalidRequest"
            && calls == before, "a malformed search is refused before the native export");
        fail = false;
        var plain = await tools.CaxExport(CancellationToken.None);
        check(plain.IsError != true && !plain.StructuredContent!.Value.TryGetProperty("itemAttributes", out _), "an export without search terms is unchanged");
    }
}
