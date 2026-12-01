using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.Enums;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW.Tags;
using TiaMcp.Model;

namespace TiaMcp.Openness.V21
{
    // safety_review and safety_inspect fioTagCheck (docs/guides/engineering-workflows.md#reviewing-the-safety-program): the data the
    // pure SafetyProgramRules and SafetyIoRules review. Exports the user F-blocks, reads the PLC tags, the configured address ranges
    // of the hardware with the F-modules among them, the PROFIsafe telegrams of drives and the failsafe channel parameters. Read-only:
    // nothing here logs on to, compiles, changes, accepts or signs the safety program.
    internal sealed partial class OpennessSession
    {
        private JObject SafetyReview(JObject args)
        {
            var plc = SelectPlc(args);
            var administration = SafetyAdministrationFor(plc.Software, out _) ?? throw new BridgeException("UnsupportedCapability", "SafetyAdministration is not available for this PLC/software configuration.");
            int maxFindings = Limit(args, 50);
            var warnings = new JArray();
            string directory = Path.Combine(ArtifactDirectory(args), "safety-review-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var review = BuildSafetyProgramReview(plc, administration, warnings, directory, args.Value<bool?>("includeChannels") != false, true);
            review["warnings"] = warnings;
            string json = Path.Combine(directory, "safety-review.json"), text = Path.Combine(directory, "safety-review.txt");
            File.WriteAllText(json, review.ToString(Newtonsoft.Json.Formatting.Indented), new UTF8Encoding(false));
            File.WriteAllText(text, SafetyProgramRules.Text(review), new UTF8Encoding(false));
            var result = Envelope();
            result["project"] = ProjectInfo(plc.Project);
            result["plcPath"] = plc.Path;
            result["isLoggedOn"] = administration.IsLoggedOnToSafetyOfflineProgram;
            result["isPasswordSet"] = administration.IsSafetyOfflineProgramPasswordSet;
            result["summary"] = SafetyProgramRules.Summary(review, maxFindings);
            result["artifact"] = FileArtifact(new FileInfo(json), "application/json");
            result["textArtifact"] = FileArtifact(new FileInfo(text), "text/plain");
            result["warnings"] = warnings;
            result["completeness"] = new JObject
            {
                ["complete"] = false, ["scopeComplete"] = warnings.Count == 0 && review["unreadBlocks"] is JArray unread && unread.Count == 0,
                ["scope"] = review["scope"],
                ["gaps"] = new JArray("Reading and reviewing does not validate, accept or approve the safety program",
                    "Acknowledgment sources and diagnostic outputs are followed inside each F-block only",
                    "F-module user data is derived from the range length and Failsafe_F_CRC_Length (not natively verified)",
                    "F-block usage rests on cross-references of the last compile; the generated F-runtime-group OB names none (G-009)",
                    "No safety login, compile, download, acceptance or runtime operation performed"),
            };
            return result;
        }

        // safety_inspect fioTagCheck: the F-I/O section of the review, without channel parameters.
        private void InspectSafetyIo(PlcSelection plc, SafetyAdministration administration, JObject args, JArray warnings, JObject result)
        {
            string directory = Path.Combine(ArtifactDirectory(args), "safety-io-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var review = BuildSafetyProgramReview(plc, administration, warnings, directory, false, false);
            result["fioTagCheck"] = new JObject
            {
                ["check"] = review["fIoCheck"], ["driveTelegrams"] = review["driveTelegrams"], ["unreadBlocks"] = review["unreadBlocks"],
                ["findings"] = new JArray(((JArray)review["findings"]).OfType<JObject>().Where(f => f.Value<string>("code")?.StartsWith("FIoOperand.", StringComparison.Ordinal) == true
                    || f.Value<string>("code") == "UnusedFIo" || f.Value<string>("code") == "FBlockNotRead").Select(f => f.DeepClone())),
            };
        }

        private JObject BuildSafetyProgramReview(PlcSelection plc, SafetyAdministration administration, JArray warnings, string directory, bool channels, bool readUsage)
        {
            var groups = new JArray(administration.RuntimeGroups.Select(group => new JObject { ["name"] = group.Name, ["mainSafetyBlockName"] = group.MainSafetyBlockName,
                ["mainSafetyBlockInstanceDbName"] = group.MainSafetyBlockIDbName, ["fObName"] = group.FOBName, ["infoDbName"] = group.InfoDbName,
                ["preProcessingName"] = group.PreProcessingName, ["postProcessingName"] = group.PostProcessingName,
                ["maximumCycleTime"] = InspectionValue(group.MaximumCycleTime), ["warnCycleTime"] = InspectionValue(group.WarnCycleTime) }));
            var signatures = new JArray(administration.ProgramSignatures.Signatures.Select(signature => new JObject { ["type"] = signature.Type.ToString(), ["value"] = InspectionValue(signature.Value) }));
            var context = SafetyReviewContext(plc, warnings, out var hardware, out var fModules);
            var blocks = ReviewedFBlocks(plc, administration, warnings, directory, context, readUsage, out var usage);
            var channelRows = channels ? SafetyChannelParameters(hardware, fModules, warnings) : new JArray();
            return SafetyProgramRules.Review(plc.Path, groups, signatures, blocks, context, usage, channelRows, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                ProfisafeAddresses(plc, context, hardware, fModules, warnings));
        }

        // Failsafe_FDestinationAddress of every F-module on the PLC's ranges and p9610 of every drive object with a PROFIsafe telegram.
        private static JArray ProfisafeAddresses(PlcSelection plc, SafetyProgramRules.Context context, HardwareEntry[] hardware, List<HardwareEntry> fModules, JArray warnings)
        {
            var owned = new HashSet<string>(context.Ranges.Where(range => range.Kind == SafetyIoRules.KindFModule).Select(range => range.ModulePath), StringComparer.Ordinal);
            var rows = new JArray(fModules.Where(module => owned.Contains(module.Path)).Select(module => new JObject { ["path"] = module.Path, ["name"] = module.Item.Name,
                ["kind"] = "fModule", ["source"] = "Failsafe_FDestinationAddress", ["address"] = FailsafeValue(module.Item, "Failsafe_FDestinationAddress") }));
            try { foreach (var row in Startdrive(() => DriveProfisafeAddresses(plc, hardware))) rows.Add(row); }
            catch (BridgeException error) when (error.Code == "UnsupportedCapability") { /* No Startdrive: no drives to read. */ }
            catch (Exception error) when (error is EngineeringException || error is InvalidOperationException || error is BridgeException)
            { warnings.Add(new JObject { ["path"] = plc.Project.Name + "/drives", ["code"] = "DriveProfisafeAddressUnread", ["message"] = error.Message }); }
            return rows;
        }

        // p9610 (PROFIsafe address) of each drive object with a PROFIsafe telegram the PLC owns or may own; Parameters first, then ReadParameters.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<JObject> DriveProfisafeAddresses(PlcSelection plc, IEnumerable<HardwareEntry> hardware)
        {
            var rows = new List<JObject>();
            foreach (var entry in hardware)
            {
                DriveObjectContainer container;
                try { container = entry.Item.GetService<DriveObjectContainer>(); } catch (Exception) { continue; }
                if (container == null) continue;
                foreach (var drive in container.DriveObjects)
                {
                    var telegrams = drive.Telegrams.Where(t => t.Type == TelegramType.SafetyTelegram).ToArray();
                    if (telegrams.Length == 0) continue;
                    var owners = telegrams.SelectMany(t => t.Addresses).SelectMany(a => a.AddressControllers).Select(controller => ControllerMatchesSelectedPlc(controller, plc.Software)).ToArray();
                    if (owners.Length > 0 && owners.All(owner => owner == false)) continue;
                    JToken value = null;
                    var parameter = drive.Parameters.Find("p9610");
                    if (parameter != null) value = DriveValue(parameter, out _)?["text"];
                    else value = DriveReadParameterRows(drive, new HashSet<int> { 9610 }, out _, out _).FirstOrDefault()?["value"]?["text"];
                    if (value?.Type == JTokenType.String && long.TryParse(value.Value<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)) value = parsed;
                    rows.Add(new JObject { ["path"] = entry.Path + "/driveObjects/" + drive.DriveObjectNumber.ToString(CultureInfo.InvariantCulture), ["name"] = entry.Item.Name,
                        ["kind"] = "drive", ["source"] = "p9610", ["address"] = value?.DeepClone() });
                }
            }
            return rows;
        }

        // Every user F-LAD/F-FBD block exported (or named as unread), the block languages of the PLC, and F-block usage from cross-references.
        private List<SafetyProgramRules.ReviewedBlock> ReviewedFBlocks(PlcSelection plc, SafetyAdministration administration, JArray warnings, string directory, SafetyProgramRules.Context context, bool readUsage, out JObject usage)
        {
            var inspected = new JObject();
            if (readUsage) InspectSafetyBlocks(plc, administration, new JObject { ["fBlockUsage"] = true, ["maxItems"] = 2000 }, warnings, inspected);
            usage = inspected["fBlockUsage"] as JObject;
            var usageByPath = ((inspected["fBlocks"]?["blocks"] as JArray) ?? new JArray()).OfType<JObject>()
                .Where(row => row.Value<string>("path") != null).GroupBy(row => row.Value<string>("path"), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Value<string>("usage"), StringComparer.Ordinal);
            var walk = new ScanBudget(50000);
            var result = new List<SafetyProgramRules.ReviewedBlock>();
            int index = 0;
            foreach (var block in AllBlocks(plc, walk))
            {
                BatchedAttributeReads.BlockAttributes values;
                try { values = BatchedAttributeReads.Block(block.Item); }
                catch (EngineeringException error) { warnings.Add(InspectionWarning(block.Path, error)); continue; }
                if (!context.Blocks.ContainsKey(values.Name)) context.Blocks[values.Name] = values.ProgrammingLanguage;
                if (values.ProgrammingLanguage != "F_LAD" && values.ProgrammingLanguage != "F_FBD") continue;
                if (block.NativeSystemGroup || ObjectIdentity.IsGeneratedPath(block.Path)) continue;
                var row = new SafetyProgramRules.ReviewedBlock { Name = values.Name, Path = block.Path, Language = values.ProgrammingLanguage,
                    Usage = usageByPath.TryGetValue(block.Path, out var value) ? value : null };
                result.Add(row);
                if (values.IsKnowHowProtected) { row.Unread = "know-how protected"; continue; }
                if (!values.IsConsistent) { row.Unread = "inconsistent; compile the safety program and review again"; continue; }
                try
                {
                    string file = Path.Combine(directory, (index++).ToString("000", CultureInfo.InvariantCulture) + "-" + SafeFileName(values.Name.Length > 60 ? values.Name.Substring(0, 60) : values.Name) + ".xml");
                    block.Item.Export(new FileInfo(file), ExportOptions.WithDefaults, DocumentInfoOptions.None);
                    row.Document = EngineeringSources.ReadXml(File.ReadAllText(file));
                    row.Networks = new JArray(GraphicalNetworkText.Render(row.Document, null, int.MaxValue).Select(network => new JObject { ["number"] = network.Number,
                        ["language"] = network.Language, ["title"] = network.Title, ["rendered"] = network.Rendered, ["text"] = network.Text }));
                }
                catch (Exception error) when (error is EngineeringException || error is IOException || error is System.Xml.XmlException || error is BridgeException || error is InvalidOperationException)
                { row.Unread = "export failed: " + error.Message; row.Document = null; }
            }
            if (walk.Truncated) warnings.Add(new JObject { ["path"] = plc.Path, ["code"] = "TraversalLimit", ["message"] = "The block walk reached its bound; F-blocks may be missing from the review." });
            return result;
        }

        // Tags of every software scope by name, the hardware ranges (SafetyIoRanges) and the F-I/O DB names.
        private static SafetyProgramRules.Context SafetyReviewContext(PlcSelection plc, JArray warnings, out HardwareEntry[] hardware, out List<HardwareEntry> fModules)
        {
            var context = new SafetyProgramRules.Context();
            var budget = new ScanBudget(200000);
            foreach (var scope in SoftwareScopes(plc, budget))
            {
                if (scope.Tags == null) continue;
                foreach (var table in AllTagTables(scope.Tags))
                    foreach (PlcTag tag in table.Tags)
                    {
                        if (!budget.Take()) break;
                        try
                        {
                            var values = BatchedAttributeReads.Tag(tag);
                            if (values.Name != null && !context.Tags.ContainsKey(values.Name)) context.Tags[values.Name] = (values.LogicalAddress, values.IsSafety);
                        }
                        catch (EngineeringException error) { warnings.Add(InspectionWarning(scope.Path + "/tags/" + table.Name, error)); }
                    }
            }
            if (budget.Truncated) warnings.Add(new JObject { ["path"] = plc.Path, ["code"] = "TraversalLimit", ["message"] = "The tag walk reached its bound; operands through missing tags are not checked." });
            context.Ranges = SafetyIoRanges(plc, warnings, out hardware, out fModules);
            foreach (var name in context.Ranges.Select(range => range.FIoDbName).Where(name => !string.IsNullOrEmpty(name))) context.FIoDbNames.Add(name);
            return context;
        }

        // Every Input/Output address range of the project's hardware that the PLC owns or may own: F-modules (an item with
        // Failsafe_FDestinationAddress and its subtree) with their user data, standard items, and drives' PROFIsafe telegrams.
        private static List<SafetyIoRules.Range> SafetyIoRanges(PlcSelection plc, JArray warnings, out HardwareEntry[] hardware, out List<HardwareEntry> fModules)
        {
            var budget = new ScanBudget(50000);
            hardware = DeviceItems(plc.Project, budget).ToArray();
            if (budget.Truncated) warnings.Add(new JObject { ["path"] = plc.Project.Name, ["code"] = "TraversalLimit", ["message"] = "The hardware walk reached its bound; operands may show as unassigned." });
            fModules = new List<HardwareEntry>();
            foreach (var entry in hardware)
                try { if (IsFIo(entry.Item)) fModules.Add(entry); }
                catch (Exception error) { warnings.Add(InspectionWarning(entry.Path, error)); } // unreadable F-I/O metadata: named, not guessed
            // The innermost F-module owns an address (an F-module inside another F-item is its own module).
            var modules = fModules.OrderByDescending(module => module.Path.Length).ToArray();
            var details = modules.ToDictionary(module => module.Path, module => (Crc: FailsafeValue(module.Item, "Failsafe_F_CRC_Length")?.ToString(),
                Db: FailsafeValue(module.Item, "Failsafe_FIODBName")?.ToString(), Number: FailsafeValue(module.Item, "Failsafe_FIODBNumber")), StringComparer.Ordinal);
            var ranges = new List<SafetyIoRules.Range>();
            foreach (var entry in hardware)
            {
                Address[] addresses;
                try { addresses = entry.Item.Addresses.ToArray(); }
                catch (Exception error) when (error is EngineeringException || error is InvalidOperationException) { warnings.Add(InspectionWarning(entry.Path + "/addresses", error)); continue; }
                foreach (var address in addresses)
                {
                    string ioType = address.IoType.ToString();
                    if (ioType != "Input" && ioType != "Output") continue;
                    var owners = address.AddressControllers.Select(controller => ControllerMatchesSelectedPlc(controller, plc.Software)).ToArray();
                    if (owners.Length > 0 && owners.All(owner => owner == false)) continue; // another PLC's I/O
                    var range = new SafetyIoRules.Range { Path = entry.Path, Name = entry.Item.Name, IoType = ioType, StartByte = address.StartAddress, LengthBits = address.Length,
                        Kind = SafetyIoRules.KindStandard, OwnerResolved = owners.Any(owner => owner == true) };
                    var module = modules.FirstOrDefault(candidate => entry.Path == candidate.Path || entry.Path.StartsWith(candidate.Path + "/", StringComparison.Ordinal));
                    if (module != null)
                    {
                        var detail = details[module.Path];
                        var (user, basis) = SafetyIoRules.FModuleUserData(address.Length, detail.Crc);
                        range.Kind = SafetyIoRules.KindFModule; range.ModulePath = module.Path; range.ModuleName = module.Item.Name;
                        range.UserDataBytes = user; range.SplitBasis = basis; range.FIoDbName = detail.Db;
                        range.FIoDbNumber = detail.Number?.Type == JTokenType.Integer ? detail.Number.Value<int>() : (int?)null;
                    }
                    ranges.Add(range);
                }
            }
            var walked = hardware;
            try { ranges = SafetyIoRules.WithDriveTelegrams(ranges, Startdrive(() => DriveSafetyTelegramRows(plc, walked))); }
            catch (BridgeException error) when (error.Code == "UnsupportedCapability") { /* No Startdrive: no drive telegrams to read. */ }
            catch (Exception error) when (error is EngineeringException || error is InvalidOperationException || error is BridgeException)
            { warnings.Add(new JObject { ["path"] = plc.Project.Name + "/drives", ["code"] = "DriveTelegramsUnread", ["message"] = "PROFIsafe telegrams of drives could not be read: " + error.Message }); }
            return ranges;
        }

        // Each drive object's PROFIsafe telegram address ranges with the telegram number (drive_observe reads the same telegrams).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<SafetyIoRules.Range> DriveSafetyTelegramRows(PlcSelection plc, IEnumerable<HardwareEntry> hardware)
        {
            var ranges = new List<SafetyIoRules.Range>();
            foreach (var entry in hardware)
            {
                DriveObjectContainer container;
                try { container = entry.Item.GetService<DriveObjectContainer>(); } catch (Exception) { continue; }
                if (container == null) continue;
                foreach (var drive in container.DriveObjects)
                    foreach (var telegram in drive.Telegrams.Where(t => t.Type == TelegramType.SafetyTelegram))
                    {
                        int number = telegram.TelegramNumber;
                        foreach (var address in telegram.Addresses)
                        {
                            string ioType = address.IoType.ToString();
                            if (ioType != "Input" && ioType != "Output") continue;
                            var owners = address.AddressControllers.Select(controller => ControllerMatchesSelectedPlc(controller, plc.Software)).ToArray();
                            if (owners.Length > 0 && owners.All(owner => owner == false)) continue;
                            var (user, basis) = SafetyIoRules.DriveTelegramUserData(number, address.Length);
                            ranges.Add(new SafetyIoRules.Range { Path = entry.Path + "/driveObjects/" + drive.DriveObjectNumber.ToString(CultureInfo.InvariantCulture) + "/telegrams/" + number.ToString(CultureInfo.InvariantCulture),
                                Name = "PROFIsafe telegram " + number.ToString(CultureInfo.InvariantCulture), ModulePath = entry.Path, ModuleName = entry.Item.Name, Kind = SafetyIoRules.KindFDriveTelegram,
                                IoType = ioType, StartByte = address.StartAddress, LengthBits = address.Length, UserDataBytes = user, SplitBasis = basis, TelegramNumber = number,
                                DriveObject = "drive object " + drive.DriveObjectNumber.ToString(CultureInfo.InvariantCulture), OwnerResolved = owners.Any(owner => owner == true) });
                        }
                    }
            }
            return ranges;
        }

        // Failsafe_* attributes of each F-module and of the Channel objects of the module and its subitems, grouped per channel.
        private static JArray SafetyChannelParameters(HardwareEntry[] hardware, List<HardwareEntry> fModules, JArray warnings)
        {
            var rows = new JArray();
            var budget = new ScanBudget(100000);
            foreach (var module in fModules)
            {
                var channels = new List<(int Number, string IoType, string Type, string Path, JObject Attributes)>();
                foreach (var item in hardware.Where(entry => entry.Path == module.Path || entry.Path.StartsWith(module.Path + "/", StringComparison.Ordinal)))
                {
                    try
                    {
                        foreach (Channel channel in item.Item.Channels)
                        {
                            string path = item.Path + "/channels/" + channel.IoType + "/" + channel.Number.ToString(CultureInfo.InvariantCulture);
                            channels.Add((channel.Number, channel.IoType.ToString(), channel.Type.ToString(), path, FailsafeAttributes(channel, budget, warnings, path)));
                        }
                    }
                    catch (Exception error) when (error is EngineeringException || error is InvalidOperationException) { warnings.Add(InspectionWarning(item.Path + "/channels", error)); }
                }
                rows.Add(SafetyProgramRules.ChannelParameters(module.Path, module.Item.Name, FailsafeAttributes(module.Item, budget, warnings, module.Path), channels));
            }
            if (budget.Truncated) warnings.Add(new JObject { ["code"] = "TraversalLimit", ["message"] = "The channel parameter read reached its bound." });
            return rows;
        }

        private static JObject FailsafeAttributes(IEngineeringObject target, ScanBudget budget, JArray warnings, string path)
        {
            var result = new JObject();
            foreach (var row in InspectionAttributes(target, budget, warnings, path, include: IsFailsafeAttribute).OfType<JObject>())
                if (row.Value<bool?>("valueCaptured") == true && row.Value<string>("name") is string name)
                {
                    result[name] = row["value"]?.DeepClone();
                    // A read-only activation is fixed by the module (the editor shows "always activated"), not a missing write route.
                    if (name == "Failsafe_Activated" && row.Value<string>("accessMode") == "Read") result[name + "@access"] = "Read";
                }
            return result;
        }
    }
}
