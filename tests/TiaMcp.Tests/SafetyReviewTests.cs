using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Openness.V21;

namespace TiaMcp.Tests;

// F-LAD/F-FBD text (block_read render=text) and the safety change review record (SafetyReviewRules). The F-FBD document is
// synthetic: hand-written in the FlgNet v5 shape of a native export, with Safety instructions as instruction parts with an
// instance, as TIA exports system instructions such as TOF. A native export of an owned F-CPU is still to be captured (docs/TODO.md).
internal static class SafetyReviewTests
{
    private static string FBlock(string networks, string interfaceMember = "") => $"""
        <Document><SW.Blocks.FB ID="0"><AttributeList><Interface><Sections xmlns="http://www.siemens.com/automation/Openness/SW/Interface/v5">
        <Section Name="Input"><Member Name="Ack" Datatype="Bool" />{interfaceMember}</Section><Section Name="Static"><Member Name="EStop1_Inst" Datatype="ESTOP1" /></Section></Sections></Interface>
        <Name>F_Guard</Name><ProgrammingLanguage>F_FBD</ProgrammingLanguage></AttributeList><ObjectList>{networks}</ObjectList></SW.Blocks.FB></Document>
        """;

    private static string Network(string id, string tag, string extraPart = "", string extraWire = "") => $"""
        <SW.Blocks.CompileUnit ID="{id}" CompositionName="CompileUnits"><AttributeList><NetworkSource>
        <FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5"><Parts>
          <Access Scope="GlobalVariable" UId="21"><Symbol><Component Name="{tag}" /></Symbol></Access>
          <Access Scope="LocalVariable" UId="22"><Symbol><Component Name="Ack" /></Symbol></Access>
          <Access Scope="LocalVariable" UId="23"><Symbol><Component Name="Release" /></Symbol></Access>
          <Part Name="ESTOP1" Version="1.2" UId="25"><Instance Scope="LocalVariable" UId="26"><Component Name="EStop1_Inst" /></Instance></Part>
          {extraPart}
        </Parts><Wires>
          <Wire UId="40"><IdentCon UId="21" /><NameCon UId="25" Name="E_STOP" /></Wire>
          <Wire UId="41"><IdentCon UId="22" /><NameCon UId="25" Name="ACK" /></Wire>
          <Wire UId="42"><NameCon UId="25" Name="Q" /><IdentCon UId="23" /></Wire>
          {extraWire}
        </Wires></FlgNet></NetworkSource><ProgrammingLanguage>F_FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
        """;

    private const string AckPart = """
        <Access Scope="LocalVariable" UId="27"><Symbol><Component Name="AckAll" /></Symbol></Access>
        <Part Name="ACK_GL" Version="1.0" UId="28"><Instance Scope="LocalVariable" UId="29"><Component Name="AckGl_Inst" /></Instance></Part>
        <Call UId="30"><CallInfo Name="F_Valve" BlockType="FB"><Instance Scope="GlobalVariable" UId="31"><Component Name="F_Valve_DB" /></Instance>
          <Parameter Name="Enable" Section="Input" Type="Bool" /></CallInfo></Call>
        """;
    private const string AckWires = """
        <Wire UId="43"><IdentCon UId="27" /><NameCon UId="28" Name="ACK_GLOB" /></Wire>
        <Wire UId="44"><IdentCon UId="23" /><NameCon UId="30" Name="Enable" /></Wire>
        """;

    internal static Task SafetyInstructionsRenderByNameAndPins()
    {
        var document = XDocument.Parse(FBlock(Network("3", "EStop_Channel", AckPart, AckWires)));
        var network = GraphicalNetworkText.Render(document).Single();
        Check.Equal("F_FBD", network.Language);
        Check.Equal(true, network.Rendered);
        Check.Equal(string.Join(Environment.NewLine,
            "ESTOP1 #EStop1_Inst(E_STOP := \"EStop_Channel\", ACK := #Ack, Q => #Release)",
            "ACK_GL #AckGl_Inst(ACK_GLOB := #AckAll)",
            "CALL \"F_Valve\" \"F_Valve_DB\"(Enable := #Release)"), network.Text);
        var response = GraphicalNetworkText.Describe(document, null, out string? complete);
        Check.Equal(true, complete!.Contains("[F_FBD, ID 3]", StringComparison.Ordinal));
        Check.Equal(true, response.Value<string>("textCoverage")!.Contains("F-LAD/F-FBD", StringComparison.Ordinal));
        return Task.CompletedTask;
    }

    internal static Task ReviewMatchesNetworksByContent()
    {
        var before = XDocument.Parse(FBlock(Network("3", "EStop_Channel") + Network("A", "Door_Channel")));
        // TIA renumbers network IDs on import: the unchanged second network has another ID and must still match.
        var after = XDocument.Parse(FBlock(Network("3", "EStop_Channel_2") + Network("B", "Door_Channel") + Network("C", "Light_Curtain"), "<Member Name=\"Mute\" Datatype=\"Bool\" />"));
        var changes = SafetyReviewRules.BlockChanges(before, after);
        Check.Equal(2, changes.Value<int>("networksBefore")); Check.Equal(3, changes.Value<int>("networksAfter"));
        Check.Equal(1, changes.Value<int>("unchangedNetworks"));
        var rows = ((JArray)changes["networkChanges"]!).Cast<JObject>().ToArray();
        Check.Equal("changed,added", string.Join(",", rows.Select(row => row.Value<string>("status"))));
        Check.Equal(true, rows[0].Value<string>("textBefore")!.Contains("\"EStop_Channel\"", StringComparison.Ordinal) && rows[0].Value<string>("textAfter")!.Contains("\"EStop_Channel_2\"", StringComparison.Ordinal));
        Check.Equal(1, rows[0].Value<int>("numberBefore")); Check.Equal(1, rows[0].Value<int>("numberAfter"));
        Check.Equal(3, rows[1].Value<int>("numberAfter")); Check.Equal(JTokenType.Null, rows[1]["numberBefore"]!.Type);
        Check.Equal(true, changes.Value<bool>("interfaceChanged"));
        Check.Equal(true, changes.Value<string>("interfaceAfter")!.Contains("Mute : Bool", StringComparison.Ordinal));
        // Unchanged block: nothing listed, interface equal.
        var same = SafetyReviewRules.BlockChanges(before, XDocument.Parse(FBlock(Network("7", "EStop_Channel") + Network("8", "Door_Channel"))));
        Check.Equal(0, ((JArray)same["networkChanges"]!).Count); Check.Equal(2, same.Value<int>("unchangedNetworks")); Check.Equal(false, same.Value<bool>("interfaceChanged"));
        // A removed network and a deleted or created block.
        var removed = SafetyReviewRules.BlockChanges(before, XDocument.Parse(FBlock(Network("3", "EStop_Channel"))));
        Check.Equal("removed", ((JArray)removed["networkChanges"]!).Single().Value<string>("status"));
        Check.Equal(2, ((JArray)SafetyReviewRules.BlockChanges(before, null)["networkChanges"]!).Count(row => row.Value<string>("status") == "removed"));
        Check.Equal(2, ((JArray)SafetyReviewRules.BlockChanges(null, before)["networkChanges"]!).Count(row => row.Value<string>("status") == "added"));
        return Task.CompletedTask;
    }

    internal static Task WorkerGuardAllowsOnlyReviewedSafetyCalls()
    {
        foreach (var (description, method) in new[] {
            ("Siemens.Engineering.Safety.SafetyAdministration.get_ProgramSignatures():X", "get_ProgramSignatures"),
            ("Siemens.Engineering.Safety.SafetyAdministration.LoginToSafetyOfflineProgram(System.Security.SecureString):Void", "LoginToSafetyOfflineProgram"),
            ("Siemens.Engineering.Safety.SafetyAdministration.LogoffFromSafetyOfflineProgram():Void", "LogoffFromSafetyOfflineProgram"),
            ("Siemens.Engineering.Safety.RuntimeGroupComposition.GetEnumerator():X", "GetEnumerator"),
            ("Siemens.Engineering.Safety.SafetyPrintout.Print(A,B,C,D):Void", "Print"),
            ("Siemens.Engineering.Safety.RuntimeGroup.GenerateGlobalFIOStatusBlock():Siemens.Engineering.SW.Blocks.PlcBlock", "GenerateGlobalFIOStatusBlock"),
            ("Siemens.Engineering.SafetyValidation.TestValidity.CheckValidity():X", "CheckValidity"),
            ("Siemens.Engineering.SW.Blocks.PlcBlock.Delete():Void", "Delete") })
            Check.Equal<string?>(null, WorkerSafetyGuard.SafetyCallRefusal(description, method));
        foreach (var (description, method) in new[] {
            ("Siemens.Engineering.Safety.SafetyAdministration.SetSafetyOfflineProgramPassword(System.Security.SecureString):Void", "SetSafetyOfflineProgramPassword"),
            ("Siemens.Engineering.Safety.SafetyAdministration.RevokeSafetyOfflineProgramPassword(System.Security.SecureString):Void", "RevokeSafetyOfflineProgramPassword"),
            ("Siemens.Engineering.Safety.SafetySettings.set_SafetyModeCanBeDisabled(Boolean):Void", "set_SafetyModeCanBeDisabled"),
            ("Siemens.Engineering.Safety.SafetySettings.CleanSystemGeneratedObjects():Void", "CleanSystemGeneratedObjects"),
            ("Siemens.Engineering.Safety.GlobalSettings.SafetyModificationsPossible(Boolean):Void", "SafetyModificationsPossible"),
            ("Siemens.Engineering.Safety.AssignmentOfBlockNumbers.set_FromFB(Int32):Void", "set_FromFB"),
            ("Siemens.Engineering.Safety.RuntimeGroupComposition.Create(System.String):X", "Create"),
            ("Siemens.Engineering.Safety.RuntimeGroup.Delete():Void", "Delete"),
            ("Siemens.Engineering.Safety.SafetySettings.SetAttribute(System.String,System.Object):Void", "SetAttribute"),
            ("Siemens.Engineering.Safety.Download.Configurations.SafetyProgram.set_CurrentSelection(X):Void", "set_CurrentSelection") })
            Check.Equal(true, WorkerSafetyGuard.SafetyCallRefusal(description, method) is not null);
        return Task.CompletedTask;
    }

    internal static Task ReviewShowsSignaturesAndAcceptance()
    {
        JObject Safety(ulong collective, ulong software, bool loggedOn = false) => new()
        {
            ["available"] = true, ["isLoggedOn"] = loggedOn,
            ["signatures"] = new JArray(new JObject { ["type"] = "CollectiveOfflineSignature", ["value"] = collective }, new JObject { ["type"] = "SoftwareOfflineSignature", ["value"] = software }),
        };
        var signatures = SafetyReviewRules.SignatureChanges(Safety(1, 2), Safety(1, 3));
        Check.Equal("CollectiveOfflineSignature:False,SoftwareOfflineSignature:True", string.Join(",", signatures.Select(row => row.Value<string>("type") + ":" + row.Value<bool>("changed"))));
        var gone = SafetyReviewRules.SignatureChanges(Safety(1, 2), new JObject { ["signatures"] = new JArray(new JObject { ["type"] = "CollectiveOfflineSignature", ["value"] = 1 }) });
        Check.Equal(true, gone.Single(row => row.Value<string>("type") == "SoftwareOfflineSignature").Value<bool>("changed"));
        var blocks = new JArray(new JObject { ["name"] = "F_Guard", ["action"] = "changed", ["programmingLanguage"] = "F_FBD" });
        foreach (var field in SafetyReviewRules.BlockChanges(XDocument.Parse(FBlock(Network("3", "A"))), XDocument.Parse(FBlock(Network("3", "B")))).Properties()) ((JObject)blocks[0]).Add(field.Name, field.Value);
        var review = SafetyReviewRules.Review("c1", "graphical_operand_set", "/projects/P/devices/F/items/F/plc/F", blocks, Safety(1, 2), Safety(5, 6), "2026-12-01T00:00:00Z");
        Check.Equal(SafetyReviewRules.Schema, review.Value<string>("schema"));
        Check.Equal(true, review.Value<bool>("signaturesChanged")); Check.Equal(true, review.Value<bool>("acceptanceRequired"));
        Check.Equal(SafetyEditRules.AcceptanceStatement, review.Value<string>("acceptance"));
        Check.Equal(false, review.Value<bool>("loggedOnAfter"));
        string text = SafetyReviewRules.Text(review);
        Check.Equal(true, text.Contains("SoftwareOfflineSignature: 2 -> 6  CHANGED", StringComparison.Ordinal));
        Check.Equal(true, text.Contains("F-block F_Guard (changed, F_FBD)", StringComparison.Ordinal));
        Check.Equal(true, text.Contains("    - ESTOP1 #EStop1_Inst(E_STOP := \"A\"", StringComparison.Ordinal) && text.Contains("    + ESTOP1 #EStop1_Inst(E_STOP := \"B\"", StringComparison.Ordinal));
        Check.Equal(true, text.Contains("ACCEPTANCE REQUIRED:", StringComparison.Ordinal));
        // An added network has no before text; the in-memory review (not re-parsed JSON) must still render (NullReferenceException, 18 Dec 2026).
        var grown = new JArray(new JObject { ["name"] = "F_Guard", ["action"] = "changed", ["programmingLanguage"] = "F_FBD" });
        foreach (var field in SafetyReviewRules.BlockChanges(XDocument.Parse(FBlock(Network("3", "A"))), XDocument.Parse(FBlock(Network("3", "A") + Network("4", "B")))).Properties()) ((JObject)grown[0]).Add(field.Name, field.Value);
        string grownText = SafetyReviewRules.Text(SafetyReviewRules.Review("c4", "safety_import_xml", "/p", grown, Safety(1, 2), Safety(5, 6), "2026-12-01T00:00:00Z"));
        Check.Equal(true, grownText.Contains("  Network 2 added", StringComparison.Ordinal) && grownText.Contains("    + ESTOP1 #EStop1_Inst(E_STOP := \"B\"", StringComparison.Ordinal));
        // A non-block safety change (an F-module address, a tag address, the F-I/O status block) prints its details.
        var detailed = SafetyReviewRules.Review("c3", "hardware_address_set", "/p", new JArray(), Safety(1, 2), Safety(1, 7), "2026-12-01T00:00:00Z");
        detailed["details"] = new JArray(new JObject { ["role"] = "safety-address-change", ["kind"] = "fModule", ["after"] = 2049 });
        Check.Equal(true, SafetyReviewRules.Text(detailed).Contains("Detail safety-address-change: {\"role\":\"safety-address-change\",\"kind\":\"fModule\",\"after\":2049}", StringComparison.Ordinal));
        var unchanged = SafetyReviewRules.Review("c2", "block_delete", "/p", new JArray(), Safety(1, 2), Safety(1, 2), "2026-12-01T00:00:00Z");
        Check.Equal(false, unchanged.Value<bool>("signaturesChanged")); Check.Equal(true, unchanged.Value<bool>("acceptanceRequired"));
        return Task.CompletedTask;
    }
}
