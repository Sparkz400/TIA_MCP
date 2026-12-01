using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;
using LocateException = TiaMcp.Openness.V21.BridgeException;

namespace TiaMcp.Tests;

// library_locate decisions over synthetic library metadata rows shaped like library_query "elements" rows.
internal static class LibraryLocateTests
{
    const string Block = "Siemens.Engineering.SW.Blocks.CodeBlockLibraryType";
    const string DataType = "Siemens.Engineering.SW.Types.PlcTypeLibraryType";
    const string Faceplate = "Siemens.Engineering.Hmi.Faceplate.FaceplateLibraryType";
    const string Target = "/projects/Fixture/devices/PLC_1";

    static JObject Type(string path, string name, string guid, string engineeringType = Block, bool doNotUse = false) => new()
    { ["kind"] = "type", ["path"] = path, ["name"] = name, ["typeGuid"] = guid, ["engineeringType"] = engineeringType, ["doNotUse"] = doNotUse, ["status"] = "Released" };

    static JObject Version(string typeGuid, string version, string versionGuid, string state = "Committed", bool isDefault = false) => new()
    { ["kind"] = "version", ["typeGuid"] = typeGuid, ["versionGuid"] = versionGuid, ["typeName"] = "x", ["version"] = version, ["state"] = state, ["isDefault"] = isDefault };

    static JObject Master(string path, string name, params string[] contents) => new()
    { ["kind"] = "masterCopy", ["masterCopyPath"] = path, ["name"] = name, ["contents"] = new JArray(contents.Select(x => new JObject { ["name"] = x, ["type"] = "Siemens.Engineering.SW.Blocks.FB" })) };

    static JObject Library(string id, string name, string kind, params JObject[] rows) => new()
    { ["libraryId"] = id, ["name"] = name, ["kind"] = kind, ["family"] = kind == "project" ? "project" : "UserGlobalLibrary", ["path"] = "C:/Fixture/" + name,
      ["revision"] = "rev-" + id, ["complete"] = true, ["rows"] = new JArray(rows) };

    static JObject Request(string name, params string[] kinds) => new() { ["name"] = name, ["kinds"] = new JArray(kinds), ["referencedBy"] = new JArray() };

    static JObject Locate(JObject request, params JObject[] libraries) =>
        LibraryLocateRules.Locate(request, new JArray(), true, libraries, new JObject { ["projectName"] = "Fixture", ["plcPath"] = Target });

    static string Status(JObject result) => result.Value<string>("status")!;

    internal static Task RequestsMergeNamesAndCompilerSymbols()
    {
        var symbols = new JArray(
            new JObject { ["kind"] = "Block", ["name"] = "Vendor_Brake", ["target"] = "PLC_1", ["location"] = new JArray("Axis_A", "3") },
            new JObject { ["kind"] = "Block", ["name"] = "vendor_brake", ["target"] = "PLC_1", ["location"] = new JArray("Axis_B", "1") },
            new JObject { ["kind"] = "Data type", ["name"] = "Vendor_Brake", ["target"] = "PLC_1", ["location"] = new JArray("Axis_A") },
            new JObject { ["kind"] = "Tag", ["name"] = "MissingFlag", ["target"] = "PLC_1", ["location"] = new JArray("Axis_A", "2") });
        var requests = LibraryLocateRules.Requests(new JArray("  \"Other_Type\" "), symbols, out var skipped);
        Check.Equal(2, requests.Count);
        Check.Equal("Other_Type", requests[0]!.Value<string>("name"));
        var brake = (JObject)requests[1]!;
        Check.Equal("Vendor_Brake", brake.Value<string>("name"));
        Check.Equal("Block,Data type", string.Join(",", brake["kinds"]!.Values<string>()));
        Check.Equal(3, ((JArray)brake["referencedBy"]!).Count);
        Check.Equal(1, skipped.Count);
        Check.Equal("MissingFlag", skipped[0]!.Value<string>("name"));
        return Task.CompletedTask;
    }

    static async Task Refused(Action action)
    {
        var error = await Check.ThrowsAsync<LocateException>(() => Task.Run(action));
        Check.Equal("InvalidRequest", error.Code);
    }

    internal static async Task RequestsRefuseInvalidNames()
    {
        await Refused(() => LibraryLocateRules.Requests(new JArray("   "), null!, out _));
        await Refused(() => LibraryLocateRules.Requests(new JArray("a\"b"), null!, out _));
        await Refused(() => LibraryLocateRules.Requests(new JArray(new string('x', 257)), null!, out _));
        await Refused(() => LibraryLocateRules.Requests(new JArray(1), null!, out _));
        await Refused(() => LibraryLocateRules.Requests(new JArray(Enumerable.Range(0, 65).Select(i => "N" + i)), null!, out _));
        await Refused(() => LibraryLocateRules.Normalize(null!));
    }

    internal static Task GlobalTypeRecommendsCommittedDefault()
    {
        var vendor = Library("g1", "VendorLib", "global",
            Type("/types/Axis/Vendor_Brake", "Vendor_Brake", "T1"),
            Version("T1", "1.0.0", "V1"), Version("T1", "1.2.0", "V3", isDefault: true), Version("T1", "1.10.0", "V4", state: "InWork"));
        var result = Locate(Request("Vendor_Brake", "Block"), Library("p", "Fixture", "project"), vendor);
        Check.Equal("globalLibrary", Status(result));
        var match = (JObject)result["matches"]![0]!;
        Check.Equal("/types/Axis", match.Value<string>("folder"));
        Check.Equal("1.2.0", match.Value<string>("defaultVersion"));
        Check.Equal("1.10.0", match["versions"]![0]!.Value<string>("version")); // numeric, not text, order
        Check.Equal("V3", match["recommendedVersion"]!.Value<string>("versionGuid"));
        var step = (JObject)result["nextStep"]!;
        Check.Equal("instantiate", step.Value<string>("action"));
        Check.Equal("library_instantiate", step.Value<string>("kind"));
        Check.Equal("g1", step["payload"]!["source"]!.Value<string>("libraryId"));
        Check.Equal("rev-g1", step["payload"]!["source"]!.Value<string>("revision"));
        Check.Equal("T1", step["payload"]!["selection"]![0]!.Value<string>("typeGuid"));
        Check.Equal(Target, step["payload"]!["target"]!.Value<string>("plcPath"));
        Check.Equal(true, step["alternative"] != null);
        return Task.CompletedTask;
    }

    internal static Task VersionSelectionFallsBackToReleasedVersions()
    {
        var inWorkDefault = Library("g1", "VendorLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"),
            Version("T1", "1.0.0", "V1"), Version("T1", "2.0.0", "V2", state: "InWork", isDefault: true));
        var result = Locate(Request("Vendor_Brake"), inWorkDefault);
        Check.Equal("V1", result["matches"]![0]!["recommendedVersion"]!.Value<string>("versionGuid"));
        Check.Equal(true, result["nextStep"]!.Value<string>("note")!.Contains("InWork"));

        var unusable = Library("g1", "VendorLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1", doNotUse: true), Version("T1", "1.0.0", "V1", isDefault: true));
        var refused = Locate(Request("Vendor_Brake"), unusable);
        Check.Equal("globalLibrary", Status(refused));
        Check.Equal(JTokenType.Null, refused["matches"]![0]!["recommendedVersion"]!.Type);
        Check.Equal("resolveVersion", refused["nextStep"]!.Value<string>("action"));
        Check.Equal(null, refused["nextStep"]!["payload"]);

        var unreleased = Library("g1", "VendorLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "0.1.0", "V1", state: "InWork", isDefault: true));
        Check.Equal("resolveVersion", Locate(Request("Vendor_Brake"), unreleased)["nextStep"]!.Value<string>("action"));
        return Task.CompletedTask;
    }

    internal static Task CaseHandlingPrefersExactSpelling()
    {
        var caseOnly = Locate(Request("vendor_brake", "Block"), Library("g1", "VendorLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "1.0.0", "V1", isDefault: true)));
        Check.Equal("globalLibrary", Status(caseOnly));
        Check.Equal("caseInsensitive", caseOnly["matches"]![0]!.Value<string>("matchKind"));

        var both = Locate(Request("Vendor_Brake", "Block"),
            Library("g1", "VendorLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "1.0.0", "V1", isDefault: true)),
            Library("g2", "OtherLib", "global", Type("/types/VENDOR_BRAKE", "VENDOR_BRAKE", "T2"), Version("T2", "1.0.0", "V2", isDefault: true)));
        Check.Equal("globalLibrary", Status(both));
        Check.Equal(1, ((JArray)both["matches"]!).Count);
        Check.Equal("g1", both["matches"]![0]!["library"]!.Value<string>("libraryId"));
        return Task.CompletedTask;
    }

    internal static Task SameNameInSeveralLibrariesIsAmbiguous()
    {
        var result = Locate(Request("Vendor_Brake", "Block"),
            Library("g1", "VendorLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "1.0.0", "V1", isDefault: true)),
            Library("g2", "VendorLib_Copy", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "1.1.0", "V2", isDefault: true)));
        Check.Equal("ambiguous", Status(result));
        Check.Equal(true, result.Value<bool>("sameTypeGuid"));
        Check.Equal(2, ((JArray)result["candidateLibraries"]!).Count);
        Check.Equal("choose", result["nextStep"]!.Value<string>("action"));
        Check.Equal(null, result["nextStep"]!["payload"]);

        var distinct = Locate(Request("Vendor_Brake"),
            Library("g1", "VendorLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "1.0.0", "V1", isDefault: true)),
            Library("g2", "OtherLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T9"), Version("T9", "1.0.0", "V9", isDefault: true)));
        Check.Equal("ambiguous", Status(distinct));
        Check.Equal(false, distinct.Value<bool>("sameTypeGuid"));
        return Task.CompletedTask;
    }

    internal static Task ProjectLibraryAndPlcTakePrecedence()
    {
        var project = Library("p", "Fixture", "project", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "1.0.0", "V1", isDefault: true));
        var global = Library("g1", "VendorLib", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "2.0.0", "V2", isDefault: true));
        var fromProject = Locate(Request("Vendor_Brake", "Block"), project, global);
        Check.Equal("projectLibrary", Status(fromProject));
        Check.Equal("p", fromProject["nextStep"]!["payload"]!["source"]!.Value<string>("libraryId"));
        Check.Equal(2, ((JArray)fromProject["matches"]!).Count);
        Check.Equal(null, fromProject["nextStep"]!["alternative"]);

        var present = LibraryLocateRules.Locate(Request("Vendor_Brake", "Block"),
            new JArray(new JObject { ["path"] = Target + "/blocks/Vendor_Brake", ["kind"] = "block", ["matchKind"] = "exact" }), true, new[] { project }, new JObject());
        Check.Equal("presentInProject", Status(present));
        Check.Equal("inspectReference", present["nextStep"]!.Value<string>("action"));

        var unchecked_ = LibraryLocateRules.Locate(Request("Vendor_Brake"), null!, true, new[] { global }, new JObject());
        Check.Equal(false, unchecked_["project"]!.Value<bool>("checked"));
        Check.Equal("globalLibrary", Status(unchecked_));
        return Task.CompletedTask;
    }

    internal static Task TypeFamiliesFollowTheCompilerKind()
    {
        var lib = Library("g1", "VendorLib", "global",
            Type("/types/Udt_Brake", "Udt_Brake", "T1", DataType), Version("T1", "1.0.0", "V1", isDefault: true),
            Type("/types/Panel_Brake", "Panel_Brake", "T2", Faceplate), Version("T2", "1.0.0", "V2", isDefault: true));
        var asBlock = Locate(Request("Udt_Brake", "Block"), lib);
        Check.Equal("notFound", Status(asBlock));
        Check.Equal(1, ((JArray)asBlock["otherMatches"]!).Count);
        Check.Equal("globalLibrary", Status(Locate(Request("Udt_Brake", "Data type"), lib)));
        Check.Equal("globalLibrary", Status(Locate(Request("Udt_Brake"), lib)));
        // A faceplate never supplies a PLC block or data type.
        var faceplate = Locate(Request("Panel_Brake"), lib);
        Check.Equal("notFound", Status(faceplate));
        Check.Equal("other", faceplate["otherMatches"]![0]!.Value<string>("family"));
        // Reported both as a called block and as a data type: only a code block can supply it.
        Check.Equal("notFound", Status(Locate(Request("Udt_Brake", "Block", "Data type"), lib)));
        return Task.CompletedTask;
    }

    internal static Task MasterCopiesMatchOnContentNames()
    {
        var lib = Library("g1", "VendorLib", "global", Master("/masterCopies/Brakes/Brake set", "Brake set", "Vendor_Brake", "Vendor_Brake_DB"));
        var result = Locate(Request("Vendor_Brake", "Block"), lib);
        Check.Equal("masterCopy", Status(result));
        Check.Equal("contentName", result["matches"]![0]!.Value<string>("matchedOn"));
        Check.Equal("/masterCopies/Brakes", result["matches"]![0]!.Value<string>("folder"));
        var payload = (JObject)result["nextStep"]!["payload"]!;
        Check.Equal("/masterCopies/Brakes/Brake set", payload["selection"]![0]!.Value<string>("masterCopyPath"));
        Check.Equal("blocks", payload.Value<string>("destinationComposition"));
        var dataType = Locate(Request("Vendor_Brake", "Data type"), lib);
        Check.Equal(null, dataType["nextStep"]!["payload"]!["destinationComposition"]);

        var typeWins = Locate(Request("Vendor_Brake", "Block"),
            Library("g2", "Other", "global", Type("/types/Vendor_Brake", "Vendor_Brake", "T1"), Version("T1", "1.0.0", "V1", isDefault: true)), lib);
        Check.Equal("globalLibrary", Status(typeWins));
        return Task.CompletedTask;
    }

    internal static Task IncompleteSearchIsUnknownNotMissing()
    {
        var partial = Library("g1", "HugeLib", "global");
        partial["complete"] = false;
        var result = Locate(Request("Vendor_Brake"), Library("p", "Fixture", "project"), partial);
        Check.Equal("unknown", Status(result));
        Check.Equal("HugeLib", result["incompleteLibraries"]![0]!.Value<string>());
        Check.Equal("notFound", Status(Locate(Request("Vendor_Brake"), Library("p", "Fixture", "project"))));
        var walk = LibraryLocateRules.Locate(Request("Vendor_Brake"), new JArray(), false, new[] { Library("p", "Fixture", "project") }, new JObject());
        Check.Equal("unknown", Status(walk));
        return Task.CompletedTask;
    }

    internal static Task ClosedLibraryHintsAreNamePrefixesOnly()
    {
        var closed = new[] {
            new JObject { ["name"] = "VendorLib", ["path"] = "C:/Libs/VendorLib.al21", ["family"] = "User" },
            new JObject { ["name"] = "Vendor", ["path"] = "C:/Libs/Vendor.al21", ["family"] = "User" },
            new JObject { ["name"] = "Other", ["path"] = "C:/Libs/Other.al21", ["family"] = "User" },
            new JObject { ["name"] = "Ve", ["path"] = "C:/Libs/Ve.al21", ["family"] = "User" } };
        var hints = LibraryLocateRules.PrefixHints("vendorlib_Brake", closed);
        Check.Equal(2, hints.Count);
        Check.Equal("VendorLib", hints[0]!.Value<string>("name"));
        Check.Equal(true, hints[0]!.Value<string>("basis")!.Contains("not searched"));
        var summary = LibraryLocateRules.Summary(new JArray(new JObject { ["status"] = "notFound" }, new JObject { ["status"] = "notFound" }, new JObject { ["status"] = "ambiguous" }));
        Check.Equal(2, summary.Value<int>("notFound"));
        Check.Equal(1, summary.Value<int>("ambiguous"));
        return Task.CompletedTask;
    }
}
