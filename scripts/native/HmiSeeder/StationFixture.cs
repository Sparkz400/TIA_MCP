using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.CommunicationConnections;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.SW;

// HmiSeeder.exe station-fixture <NEW-output-directory>
// An owned WinCC RT Advanced fixture for the Classic station view: one CPU 1511-1 PN with a UDT, an FB whose static HMI
// member has that type and two instance DBs; an HMI connection; tag table Station_A with the structured tag
// "StationA_DB.HMI" (a dotted name, as TIA names a tag dragged from a DB member); a start screen (master-copy route of
// 11 November 2026); a prototype screen with one item per station role except the LED faceplate (no faceplate type);
// and an empty screen Station. Compiles both devices, saves and archives. Never opens an existing project.
internal static partial class Program
{
    private const string StationTypeSource = "TYPE \"StationValues\"\nVERSION : 0.1\n   STRUCT\n      Values : Struct\n         Voltage_L1 : Real;\n         Voltage_L2 : Real;\n         Voltage_L3 : Real;\n         Power : Real;\n         Energy : Real;\n      END_STRUCT;\n      Status : Struct\n         Running : Bool;\n         Fault : Bool;\n      END_STRUCT;\n   END_STRUCT;\nEND_TYPE\n\n"
        + "FUNCTION_BLOCK \"StationFB\"\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 0.1\n   VAR\n      HMI : \"StationValues\";\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n\n"
        + "DATA_BLOCK \"StationA_DB\"\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 0.1\n\"StationFB\"\nBEGIN\nEND_DATA_BLOCK\n\n"
        + "DATA_BLOCK \"StationB_DB\"\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 0.1\n\"StationFB\"\nBEGIN\nEND_DATA_BLOCK\n";

    // Export-local IDs must be unique within one document; the inputs below are written with ID="0" and numbered here.
    private static string Numbered(string xml)
    {
        int next = 0;
        return System.Text.RegularExpressions.Regex.Replace(xml, "ID=\"0\"", match => "ID=\"" + (next++).ToString("X") + "\"");
    }

    // The structured tag names only its PLC links; V21 derives the members from the PLC data type (run of 8 December 2026).
    private static string StationTagTable(string connection) => Numbered(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><Hmi.Tag.TagTable ID=\"0\"><AttributeList><Name>Station_A</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.Tag ID=\"1\" CompositionName=\"Tags\"><AttributeList><Name>StationA_DB.HMI</Name></AttributeList><LinkList>"
        + "<AcquisitionCycle TargetID=\"@OpenLink\"><Name>1 s</Name></AcquisitionCycle><Connection TargetID=\"@OpenLink\"><Name>" + connection + "</Name></Connection>"
        + "<ControllerTag TargetID=\"@OpenLink\"><Name>StationA_DB.HMI</Name></ControllerTag><DataType TargetID=\"@OpenLink\"><Name>StationValues</Name></DataType>"
        + "<HmiDataType TargetID=\"@OpenLink\"><Name>StationValues</Name></HmiDataType></LinkList>"
        + "</Hmi.Tag.Tag></ObjectList></Hmi.Tag.TagTable></Document>");

    private static string StationText(string composition, string text) => "<MultilingualText ID=\"0\" CompositionName=\"" + composition + "\"><ObjectList>"
        + string.Concat(new[] { "de-DE", "en-US" }.Select(culture => "<MultilingualTextItem ID=\"0\" CompositionName=\"Items\"><AttributeList><Culture>" + culture + "</Culture><Text><body><p>"
            + (culture == "de-DE" ? text : "") + "</p></body></Text></AttributeList></MultilingualTextItem>")) + "</ObjectList></MultilingualText>";
    private static string StationBox(string name, int left, int top, int width, int height) =>
        "<ObjectName>" + name + "</ObjectName><Left>" + left + "</Left><Top>" + top + "</Top><Width>" + width + "</Width><Height>" + height + "</Height>";
    private static string StationLink(string reference) => "<LinkList><Tag TargetID=\"@OpenLink\"><Name>" + reference + "</Name></Tag></LinkList>";

    // One native-shaped item per station role (structure of V21 Classic exports); TIA fills the attributes left out.
    private static string StationPrototypes() => Numbered(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><Hmi.Screen.Screen ID=\"0\"><AttributeList><Name>Prototypes</Name></AttributeList><ObjectList>"
        + "<Hmi.Screen.ScreenLayer ID=\"0\" CompositionName=\"Layers\"><AttributeList><Index>0</Index><Name /><VisibleES>true</VisibleES></AttributeList><ObjectList>"
        + "<Hmi.Screen.Rectangle ID=\"0\" CompositionName=\"ScreenItems\"><AttributeList><BackColor>239, 239, 239</BackColor>" + StationBox("ProtoPanel", 20, 20, 400, 200) + "</AttributeList></Hmi.Screen.Rectangle>"
        + "<Hmi.Screen.Button ID=\"0\" CompositionName=\"ScreenItems\"><AttributeList>" + StationBox("ProtoHeader", 20, 20, 400, 30) + "<Mode>Text</Mode></AttributeList></Hmi.Screen.Button>"
        + "<Hmi.Screen.TextField ID=\"0\" CompositionName=\"ScreenItems\"><AttributeList>" + StationBox("ProtoHeadline", 30, 20, 380, 30) + "</AttributeList><ObjectList>" + StationText("Text", "Kopfzeile") + "</ObjectList></Hmi.Screen.TextField>"
        + "<Hmi.Screen.TextField ID=\"0\" CompositionName=\"ScreenItems\"><AttributeList>" + StationBox("ProtoLabel", 30, 60, 200, 40) + "</AttributeList><ObjectList>" + StationText("Text", "Bezeichnung") + "</ObjectList></Hmi.Screen.TextField>"
        + "<Hmi.Screen.IOField ID=\"0\" CompositionName=\"ScreenItems\"><AttributeList>" + StationBox("ProtoValue", 300, 60, 100, 40) + "<FieldLength>5</FieldLength><FormatPattern>999.9</FormatPattern><Mode>Output</Mode></AttributeList><ObjectList>"
        + "<Hmi.Screen.Property ID=\"0\" CompositionName=\"Properties\"><AttributeList><Name>ProcessValue</Name></AttributeList><ObjectList><Hmi.Dynamic.TagConnectionDynamic ID=\"0\" CompositionName=\"Dynamic\">"
        + StationLink("\"StationA_DB.HMI\".Values.Power") + "</Hmi.Dynamic.TagConnectionDynamic></ObjectList></Hmi.Screen.Property></ObjectList></Hmi.Screen.IOField>"
        + "<Hmi.Screen.Line ID=\"0\" CompositionName=\"ScreenItems\"><AttributeList>" + StationBox("ProtoLine", 30, 100, 380, 0) + "<StartLeft>30</StartLeft><EndLeft>410</EndLeft><StartTop>100</StartTop><EndTop>100</EndTop></AttributeList></Hmi.Screen.Line>"
        + "<Hmi.Screen.TextField ID=\"0\" CompositionName=\"ScreenItems\"><AttributeList>" + StationBox("ProtoIndicator", 30, 110, 180, 34) + "<BackColor>223, 223, 223</BackColor><BackFillStyle>Solid</BackFillStyle></AttributeList><ObjectList>"
        + "<Hmi.Dynamic.RangeAppearanceAnimation ID=\"0\" CompositionName=\"Animations\"><AttributeList><Name>RangeAppearanceAnimation</Name></AttributeList><ObjectList>"
        + "<Hmi.Dynamic.TagElementTrigger ID=\"0\" CompositionName=\"RangeTag\">" + StationLink("\"StationA_DB.HMI\".Status.Fault") + "</Hmi.Dynamic.TagElementTrigger>"
        + "<Hmi.Dynamic.Range ID=\"0\" CompositionName=\"RangeValues\"><AttributeList><BackColor>223, 223, 223</BackColor><FlashingType>No</FlashingType><ForeColor>128, 128, 128</ForeColor><LowerLimit>0</LowerLimit><UpperLimit>0</UpperLimit></AttributeList></Hmi.Dynamic.Range>"
        + "<Hmi.Dynamic.Range ID=\"0\" CompositionName=\"RangeValues\"><AttributeList><BackColor>255, 0, 0</BackColor><FlashingType>No</FlashingType><ForeColor>255, 255, 255</ForeColor><LowerLimit>1</LowerLimit><UpperLimit>1</UpperLimit></AttributeList></Hmi.Dynamic.Range>"
        + "</ObjectList></Hmi.Dynamic.RangeAppearanceAnimation>" + StationText("Text", "Anzeige") + "</ObjectList></Hmi.Screen.TextField>"
        + "</ObjectList></Hmi.Screen.ScreenLayer></ObjectList></Hmi.Screen.Screen></Document>");

    private static string StationScreen(string name, bool item) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><Hmi.Screen.Screen ID=\"0\"><AttributeList><Name>" + name + "</Name></AttributeList>"
        + (item ? "<ObjectList><Hmi.Screen.ScreenLayer ID=\"1\" CompositionName=\"Layers\"><AttributeList><Index>0</Index><Name /><VisibleES>true</VisibleES></AttributeList><ObjectList><Hmi.Screen.Rectangle ID=\"2\" CompositionName=\"ScreenItems\"><AttributeList>"
            + StationBox("StartFrame", 10, 10, 200, 100) + "</AttributeList></Hmi.Screen.Rectangle></ObjectList></Hmi.Screen.ScreenLayer></ObjectList>" : "")
        + "</Hmi.Screen.Screen></Document>";

    private static int StationFixture(string output)
    {
        Output = Path.GetFullPath(output);
        if (Directory.Exists(Output) || File.Exists(Output)) throw new InvalidOperationException("Choose a new output directory; existing evidence is never overwritten.");
        Directory.CreateDirectory(Output);
        var steps = new JObject();
        Report = new JObject { ["schemaVersion"] = 1, ["fixture"] = "classic-station-view", ["completed"] = false, ["startedUtc"] = DateTime.UtcNow.ToString("O"),
            ["scope"] = "New scratch project in an owned headless Portal; no existing project is opened", ["runtimeVerified"] = false, ["steps"] = steps,
            ["seederSha256"] = Hash(System.Reflection.Assembly.GetExecutingAssembly().Location) };
        Persist();
        JToken Step(string name, Func<JToken> body)
        {
            try { var result = body() ?? new JObject { ["status"] = "done" }; steps[name] = result; Persist(); return result; }
            catch (Exception ex) { steps[name] = new JObject { ["error"] = Error(ex) }; Persist(); throw; }
        }
        string Input(string name, string xml) { string file = Path.Combine(Output, name); File.WriteAllText(file, xml); return file; }
        object Import(object composition, string file) => composition.GetType().GetMethod("Import", new[] { typeof(FileInfo), typeof(ImportOptions) }).Invoke(composition, new object[] { new FileInfo(file), ImportOptions.None });
        void Export(object item, string name) => item.GetType().GetMethod("Export", new[] { typeof(FileInfo), typeof(ExportOptions) }).Invoke(item, new object[] { new FileInfo(Path.Combine(Output, "exports", name)), ExportOptions.WithDefaults });
        Directory.CreateDirectory(Path.Combine(Output, "exports"));
        using (var portal = new TiaPortal(TiaPortalMode.WithoutUserInterface))
        {
            Report["processId"] = portal.GetCurrentProcess().Id; Persist();
            Project project = null;
            try
            {
                project = portal.Projects.Create(new DirectoryInfo(Path.Combine(Output, "project")), "TiaMcpStation_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Report["projectPath"] = project.Path.FullName;
                Step("languages", () => ConfigureResourceLanguages(project));
                Device hmiDevice = null; Software hmi = null;
                Step("hmiDevice", () => {
                    var selected = portal.HardwareCatalog.Find("WinCC RT Advanced").Where(item => string.Equals(item.TypeName, "WinCC RT Advanced", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(item => item.Version).ThenBy(item => item.TypeIdentifier, StringComparer.Ordinal).First();
                    hmiDevice = project.Devices.CreateWithItem(selected.TypeIdentifier, null, "HmiDevice_A");
                    Func<Software> find = () => Items(hmiDevice.DeviceItems).Select(item => item.GetService<SoftwareContainer>()?.Software)
                        .FirstOrDefault(sw => sw != null && sw.GetType().FullName.StartsWith("Siemens.Engineering.Hmi.", StringComparison.Ordinal));
                    var row = new JObject { ["typeIdentifier"] = selected.TypeIdentifier };
                    hmi = find();
                    if (hmi == null) { row["plug"] = PlugHmiApplication(hmiDevice, selected.TypeIdentifier, 1); hmi = find(); }
                    if (hmi == null) throw new InvalidOperationException("The created device exposes no Classic HMI software.");
                    row["software"] = hmi.Name; row["softwareType"] = hmi.GetType().FullName;
                    return row;
                });
                Device plcDevice = null; DeviceItem plcItem = null; PlcSoftware plc = null;
                Step("plc", () => {
                    var selected = portal.HardwareCatalog.Find("CPU 1511-1 PN").Where(item => item.TypeName == "CPU 1511-1 PN").OrderByDescending(item => item.Version).First();
                    plcDevice = project.Devices.CreateWithItem(selected.TypeIdentifier, "PLC_A", "PlcDevice_A");
                    plcItem = Items(plcDevice.DeviceItems).Single(item => item.GetService<SoftwareContainer>()?.Software is PlcSoftware);
                    plc = (PlcSoftware)plcItem.GetService<SoftwareContainer>().Software;
                    var row = new JObject { ["typeIdentifier"] = selected.TypeIdentifier, ["software"] = plc.Name };
                    row["configurationProtection"] = ConfigureNewFixtureCpu(plcItem, Output);
                    row["runtimeUser"] = ConfigureNewFixtureRuntimeUser(project, plcDevice, Output);
                    string scl = Path.Combine(Output, "input_station.scl");
                    File.WriteAllText(scl, StationTypeSource);
                    plc.ExternalSourceGroup.ExternalSources.CreateFromFile("StationSource", scl).GenerateBlocksFromSource();
                    row["blocks"] = new JArray(plc.BlockGroup.Blocks.Select(b => b.Name));
                    return row;
                });
                string connectionName = null;
                Step("connection", () => {
                    var hmiItem = Items(hmiDevice.DeviceItems).Single(item => { var sw = item.GetService<SoftwareContainer>()?.Software; return sw != null && sw.GetType().FullName.StartsWith("Siemens.Engineering.Hmi", StringComparison.Ordinal); });
                    var row = new JObject();
                    var localNodes = Items(hmiDevice.DeviceItems).SelectMany(item => item.GetService<NetworkInterface>()?.Nodes ?? Enumerable.Empty<Node>()).ToList();
                    if (localNodes.Count == 0)
                    {
                        row["interfacePrerequisite"] = AddPcInterface(portal, hmiDevice, 0);
                        localNodes = Items(hmiDevice.DeviceItems).SelectMany(item => item.GetService<NetworkInterface>()?.Nodes ?? Enumerable.Empty<Node>()).ToList();
                    }
                    if (localNodes.Count == 0) throw new InvalidOperationException("The HMI exposes no network node.");
                    var partnerNode = Items(plcDevice.DeviceItems).SelectMany(item => item.GetService<NetworkInterface>()?.Nodes ?? Enumerable.Empty<Node>()).First();
                    var subnet = localNodes[0].CreateAndConnectToSubnet("StationSubnet");
                    partnerNode.ConnectToSubnet(subnet);
                    var management = hmiItem.GetService<CommunicationManagement>() ?? throw new InvalidOperationException("The HMI runtime item exposes no CommunicationManagement.");
                    var connection = management.Connections.Create<HmiConnection>(localNodes[0], plcItem, partnerNode);
                    connectionName = connection.LocalConnectionName;
                    row["localConnectionName"] = connectionName; row["isValid"] = connection.IsValid;
                    return row;
                });
                Step("plcCompile", () => new JObject { ["hardware"] = HardwareCompile(plcDevice), ["software"] = Compile(new[] { (Software)plc }) });
                // A screen created from a master copy in an HMI without screens becomes its start screen (11 November 2026).
                Step("startScreen", () => {
                    object screens = Get(Get(hmi, "ScreenFolder"), "Screens");
                    Import(screens, Input("input_start.xml", StationScreen("Start", true)));
                    var seeded = Call(screens, "Find", "Start");
                    var master = project.ProjectLibrary.MasterCopyFolder.MasterCopies.Create((IMasterCopySource)seeded);
                    seeded.GetType().GetMethod("Delete", Type.EmptyTypes).Invoke(seeded, null);
                    var createFrom = screens.GetType().GetMethods().First(m => m.Name == "CreateFrom" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(MasterCopy));
                    var created = createFrom.Invoke(screens, new object[] { master });
                    string name = Convert.ToString(Get(created, "Name"));
                    master.Delete();
                    return new JObject { ["route"] = "import, master copy, delete, CreateFrom(masterCopy)", ["screen"] = name };
                });
                Step("tagTable", () => {
                    object tables = Get(Get(hmi, "TagFolder"), "TagTables");
                    var row = new JObject();
                    var infos = ((IEngineeringComposition)tables).GetCreationInfos();
                    row["tagTablesCreationInfos"] = new JArray(infos.Select(info => new JObject { ["type"] = info.Type.FullName,
                        ["parameters"] = new JArray(info.ParameterInfos.Select(p => new JObject { ["name"] = p.Name, ["mandatory"] = p.IsMandatory })) }));
                    Import(tables, Input("input_station_a.xml", StationTagTable(connectionName)));
                    Export(Call(tables, "Find", "Station_A"), "Station_A.xml");
                    return row;
                });
                Step("screens", () => {
                    object screens = Get(Get(hmi, "ScreenFolder"), "Screens");
                    Import(screens, Input("input_prototypes.xml", StationPrototypes()));
                    Import(screens, Input("input_station.xml", StationScreen("Station", false)));
                    foreach (string name in new[] { "Start", "Prototypes", "Station" }) Export(Call(screens, "Find", name), name + ".xml");
                    return null;
                });
                Step("hmiCompile", () => Compile(new[] { hmi }));
                Step("archive", () => {
                    project.Save();
                    project.Archive(new DirectoryInfo(Output), "station.zap21", ProjectArchivationMode.Compressed);
                    string archive = Path.Combine(Output, "station.zap21");
                    return new JObject { ["path"] = archive, ["sha256"] = Hash(archive) };
                });
                Report["completed"] = CompileSucceeded((JArray)steps["hmiCompile"]) && CompileSucceeded((JArray)steps["plcCompile"]["software"]);
            }
            finally { if (project != null) { try { project.Close(); } catch (Exception ex) { Report["closeError"] = Error(ex); } } Persist(); }
            portal.GetCurrentProcess().Dispose();
        }
        Report["finishedUtc"] = DateTime.UtcNow.ToString("O"); Persist();
        Console.WriteLine(new JObject { ["report"] = Path.Combine(Output, "native-report.json"), ["completed"] = Report["completed"] }.ToString(Formatting.None));
        return Report.Value<bool>("completed") ? 0 : 1;
    }

    private static JObject HardwareCompile(Device device)
    {
        var result = device.GetService<Siemens.Engineering.Compiler.ICompilable>().Compile();
        return new JObject { ["state"] = result.State.ToString(), ["errorCount"] = result.ErrorCount, ["warningCount"] = result.WarningCount };
    }
}
