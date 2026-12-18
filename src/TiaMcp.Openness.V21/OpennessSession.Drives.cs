#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.DFI;
using Siemens.Engineering.MC.Drives.Enums;
using TiaMcp.Analysis;

namespace TiaMcp.Openness.V21
{
    // Startdrive is optional. Its types appear only in NoInlining methods reached through Startdrive(...),
    // so a missing Siemens.Engineering.Startdrive assembly fails the drive call, never worker start.
    internal sealed partial class OpennessSession
    {
        private static bool StartdriveMissing(Exception error) => (error is FileNotFoundException || error is FileLoadException || error is TypeLoadException)
            && error.Message.IndexOf("Startdrive", StringComparison.OrdinalIgnoreCase) >= 0;

        private static T Startdrive<T>(Func<T> action)
        {
            try { return action(); }
            catch (Exception error) when (StartdriveMissing(error))
            { throw new BridgeException("UnsupportedCapability", "SINAMICS Startdrive Openness (Siemens.Engineering.Startdrive) is not installed or cannot be loaded."); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ApiObservation ProbeDriveContainer(DeviceItem item, JArray probes) => ProbeCapabilityService<DriveObjectContainer>(item, "hardware", probes);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveObserve(JObject args)
        {
            var project = SelectProject(args);
            string wanted = args.Value<string>("hardwarePath");
            var offsetToken = args["parameterOffset"];
            int offset = offsetToken == null || offsetToken.Type == JTokenType.Null ? 0
                : offsetToken.Type == JTokenType.Integer && offsetToken.Value<long>() >= 0 && offsetToken.Value<long>() <= int.MaxValue ? offsetToken.Value<int>()
                : throw new BridgeException("InvalidRequest", "parameterOffset must be a nonnegative integer.");
            var driveOffsetToken = args["driveOffset"];
            int driveOffset = driveOffsetToken == null || driveOffsetToken.Type == JTokenType.Null ? 0
                : driveOffsetToken.Type == JTokenType.Integer && driveOffsetToken.Value<long>() >= 0 && driveOffsetToken.Value<long>() <= int.MaxValue ? driveOffsetToken.Value<int>()
                : throw new BridgeException("InvalidRequest", "driveOffset must be a nonnegative integer.");
            var reference = args["reference"] == null || args["reference"].Type == JTokenType.Null ? null
                : args["reference"] as JObject ?? throw new BridgeException("InvalidRequest", "reference must be an object with hardwarePath and driveObjectNumber or driveObjectIndex.");
            string referenceKey = DriveMotorDataRules.ReferenceKey(reference);
            var requested = DriveIntegers(args, "parameterNumbers", int.MaxValue, 4096);
            // A comparison without parameterNumbers compares the motor data and controller settings, not every parameter.
            if (requested == null && reference != null) requested = DriveMotorDataRules.DefaultNumbers;
            var numbers = requested == null ? null : new HashSet<int>(requested);
            var motors = DriveIntegers(args, "motorDataSets", ushort.MaxValue, 16);
            var encoders = DriveIntegers(args, "encoderNumbers", ushort.MaxValue, 16);
            bool includeComponents = DriveFlag(args, "includeComponents"), readParameters = DriveFlag(args, "includeReadParameters");
            // #369: the non-public AdvancedParameters fallback, refused here before any native access unless gated and requested.
            var advanced = DriveAdvancedParameterRules.ObserveRequest(args, Program.NonPublicComposition);
            var advancedProbes = new List<(string DriveId, string Status, string Reason)>();
            var lookup = new ScanBudget(50000);
            var budget = new ScanBudget(Limit(args, 500));
            var warnings = new JArray();
            var drives = new JArray();
            var components = includeComponents ? new JArray() : null;
            var probeErrors = new JObject();
            // Discovery first, bounded on its own: the row budget below pages the detail, never the list of drives.
            var hosts = DriveHosts(project, lookup, warnings, components, probeErrors);
            // Listing every drive, an item whose every drive object is listed at another item is folded into that item's row
            // (driveObjectsAlsoListedAt), so a drive reached through several items is one drive. An exact hardwarePath still
            // resolves at any of them and reports every object of its own container.
            int folded = string.IsNullOrWhiteSpace(wanted) ? hosts.RemoveAll(host => host.Folded) : 0;
            if (!string.IsNullOrWhiteSpace(wanted))
            {
                hosts = hosts.Where(host => string.Equals(host.Path, wanted, StringComparison.Ordinal)).ToList();
                if (hosts.Count == 0)
                {
                    if (lookup.Truncated) throw new BridgeException("TraversalLimit", "Drive lookup reached its traversal bound; hardwarePath could not be resolved.");
                    if (components?.Any(component => component.Value<string>("hardwarePath") == wanted) == true || DeviceItems(project, new ScanBudget(50000)).Any(entry => entry.Path == wanted))
                        throw new BridgeException("UnsupportedCapability", "The selected hardware item exposes no Startdrive DriveObjectContainer service.");
                    throw new BridgeException("HardwareNotFound", "No hardware item matches hardwarePath.");
                }
                components = components == null ? null : new JArray(components.Where(component => component.Value<string>("hardwarePath") == wanted));
            }
            if (driveOffset > hosts.Count) throw new BridgeException("InvalidCursor", "driveOffset lies beyond the " + hosts.Count + " discovered drives.");
            int? nextDriveOffset = null; var unobserved = new JArray(); var compared = new List<JObject>();
            for (int h = driveOffset; h < hosts.Count; h++)
            {
                var host = hosts[h];
                if (budget.Truncated) { nextDriveOffset = nextDriveOffset ?? h; unobserved.Add(host.Path); continue; }
                var objects = new JArray();
                var identity = DriveHostIdentity(host.Item, host.Path);
                var row = new JObject { ["hardwarePath"] = host.Path, ["name"] = DriveRead(() => host.Item.Name), ["typeIdentifier"] = DriveRead(() => host.Item.TypeIdentifier),
                    ["devicePath"] = host.DevicePath, ["reachedBy"] = host.ReachedBy, ["identity"] = identity, ["driveObjectsListedAt"] = host.SharedWith,
                    ["driveObjectsAlsoListedAt"] = host.AlsoListedAt.Count == 0 || !string.IsNullOrWhiteSpace(wanted) ? null : new JArray(host.AlsoListedAt), ["driveObjects"] = objects };
                drives.Add(row);
                bool complete = true;
                if (host.ObjectsError != null) { warnings.Add(InspectionWarning(host.Path, host.ObjectsError)); complete = false; }
                else
                {
                    try
                    {
                        // Handles come from the whole container, so DO@<index> stays the container position even when objects are listed at another item.
                        var all = host.Container.DriveObjects.ToList();
                        var errors = new Exception[all.Count];
                        var handles = DriveObjectNumbers(all, errors);
                        bool byIndex = DriveObjectRules.ByIndex(handles);
                        var entry = new HardwareEntry { Item = host.Item, Path = host.Path };
                        for (int i = 0; i < all.Count; i++)
                        {
                            // Listing every drive, an object shared by several items is reported at the first; an exact
                            // hardwarePath reports every object of its own container.
                            if (string.IsNullOrWhiteSpace(wanted) && !host.Objects.Contains(all[i])) continue;
                            if (!budget.Take()) { complete = false; break; }
                            string driveId = DriveObjectRules.DriveId(byIndex, handles[i], i);
                            if (errors[i] != null) warnings.Add(InspectionWarning(host.Path + "#" + driveId + "/driveObjectNumber", errors[i]));
                            var observed = ObserveDriveObject(all[i], entry, identity, driveId, byIndex ? null : handles[i], byIndex ? i : (int?)null, numbers, offset, motors, encoders, budget, warnings, readParameters);
                            if (advanced != null)
                            {
                                observed["advancedParameters"] = ObserveAdvancedParameters(all[i], advanced, out string advancedStatus, out string advancedReason);
                                advancedProbes.Add((driveId, advancedStatus, advancedReason));
                            }
                            objects.Add(observed);
                            if (observed["nextParameterOffset"]?.Type == JTokenType.Integer || observed.Value<bool>("parameterScanTruncated")) complete = false;
                            if (reference != null)
                                compared.Add(new JObject { ["key"] = DriveMotorDataRules.Key(host.Path, driveId), ["hardwarePath"] = host.Path, ["driveId"] = driveId,
                                    ["parameters"] = observed["snapshot"]["parameters"], ["sources"] = observed["parameterSources"],
                                    ["complete"] = observed["nextParameterOffset"]?.Type != JTokenType.Integer && !observed.Value<bool>("parameterScanTruncated") });
                        }
                    }
                    catch (Exception exception) { warnings.Add(InspectionWarning(host.Path, exception)); complete = false; }
                }
                // The budget ran out somewhere in this drive (a telegram or motor entry as well as a parameter): not complete.
                if (budget.Truncated) complete = false;
                row["complete"] = complete;
                if (!complete && budget.Truncated) nextDriveOffset = nextDriveOffset ?? h;
            }
            if (lookup.Truncated) warnings.Add("Hardware lookup reached its 50000-item traversal bound; later drives are not discovered.");
            if (advanced != null)
            {
                RecordAdvancedProbe("drive_observe", advancedProbes.Select(p => p.Status).ToList());
                if (!advancedProbes.Any(p => p.Status == DriveAdvancedParameterRules.Available)) throw DriveAdvancedParameterRules.Unavailable(wanted, advancedProbes);
            }
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            result["drives"] = drives;
            result["discovery"] = new JObject { ["drivesDiscovered"] = hosts.Count, ["driveItemsFolded"] = folded, ["driveOffset"] = driveOffset, ["drivesReturned"] = drives.Count,
                ["nextDriveOffset"] = nextDriveOffset, ["unobservedDrives"] = unobserved, ["lookupVisited"] = lookup.Used, ["lookupTruncated"] = lookup.Truncated,
                ["components"] = components, ["componentsChecked"] = includeComponents, ["componentsTruncated"] = components != null && components.Count >= 2000,
                ["probeErrors"] = probeErrors.Count == 0 ? null : probeErrors, ["readParametersChecked"] = readParameters,
                ["basis"] = "Every device item of every device (nested modules and submodules included, and items a device lists only in its Items association) asked for DriveObjectContainer. A drive object several items list (an S210's drive control, motor, measuring system and encoder evaluation items) is one object, reported at the first item; without hardwarePath the other items are folded into that row (driveObjectsAlsoListedAt, driveItemsFolded) and are not counted as drives. components lists items without drive objects that expose another Startdrive drive service (DriveItemHardwareModule, ModuleAccessPoint): drive hardware whose drive objects sit at another item. When maxItems ends a page, nextDriveOffset is the first drive not fully observed; pass it as driveOffset." };
            result["parameterOffset"] = offset;
            result["parameterNumbers"] = requested == null ? null : new JArray(requested.OrderBy(n => n));
            if (advanced != null)
                result["advancedParameters"] = new JObject { ["names"] = new JArray(advanced), ["composition"] = DriveAdvancedParameterRules.CompositionName,
                    ["provenance"] = DriveAdvancedParameterRules.Provenance, ["warning"] = DriveAdvancedParameterRules.Warning,
                    ["basis"] = "driveObjects[].advancedParameters holds rows read by DriveParameterComposition.Find(name) on GetComposition(\"AdvancedParameters\"); they are not part of the review snapshot, parameterSources or the comparison, and are never offline write candidates." };
            if (reference != null)
            {
                // The reference is read on its own, outside the page and the row budget, so it compares on every page and
                // with a hardwarePath filter; a wrong handle refuses like a change payload's.
                var referenceRow = DriveReferenceRow(project, reference, numbers);
                compared.RemoveAll(row => row.Value<string>("key") == referenceKey);
                compared.Insert(0, referenceRow);
                result["comparison"] = DriveMotorDataRules.Compare(compared, referenceKey, numbers);
            }
            result["reviewFormat"] = "Each driveObjects[].snapshot is a drive-profile-review-request.v2 before/after snapshot for that drive's hardwarePath. driveId is the local handle DO<driveObjectNumber>; on a drive where any drive object number cannot be read, every object reports driveObjectNumber null and driveObjectIndex (its zero-based position in the drive's DriveObjects), and driveId is DO@<driveObjectIndex>. parameterSources says per parameter name whether it is a p- or r-parameter, which composition it was read from and whether it is an offline write candidate.";
            result["warnings"] = warnings;
            var completeness = InspectionCoverage(budget, warnings, "Offline Startdrive drive objects, DriveObject.Parameters values/units/limits (requested numbers that Parameters lacks are read from DriveObject.ReadParameters), BICO source references, telegrams with directional byte sizes and Address ranges, and explicitly requested motor/encoder configuration entries.",
                "Parameter access is reported unknown; Openness does not expose per-parameter write access", "Bits sub-compositions are not expanded; ReadParameters is read only for requested numbers that Parameters lacks",
                "Telegram addresses use the hardware Address convention (start byte, length in bits); PLC ownership, PKW and hardware identifiers are not resolved",
                "Drive family and parameter set are not exposed; order number and firmware come from the nearest item (self, parent items, device) that exposes them",
                "Parameters are paged per drive object with parameterOffset; nextParameterOffset marks the first omitted row; drives are paged with driveOffset", "No online values, upload, download or RAM-to-ROM");
            if (lookup.Truncated) { completeness["scopeComplete"] = false; completeness["truncated"] = true; }
            result["completeness"] = completeness;
            return result;
        }

        private static bool DriveFlag(JObject args, string name)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null) return true;
            return token.Type == JTokenType.Boolean ? token.Value<bool>() : throw new BridgeException("InvalidRequest", name + " must be true or false.");
        }

        // The reference drive object's rows for the comparison, resolved like a change payload's handle and read in full.
        private JObject DriveReferenceRow(Project project, JObject reference, HashSet<int> numbers)
        {
            DriveObjectRules.Handle(reference);
            var host = DriveHostAt(project, reference);
            var objects = host.Container.DriveObjects.ToList();
            var handles = DriveObjectNumbers(objects, new Exception[objects.Count]);
            int index = DriveObjectRules.Resolve(reference, handles);
            bool byIndex = DriveObjectRules.ByIndex(handles);
            string driveId = DriveObjectRules.DriveId(byIndex, handles[index], index);
            var observed = ObserveDriveObject(objects[index], new HardwareEntry { Item = host.Item, Path = host.Path }, DriveHostIdentity(host.Item, host.Path), driveId,
                byIndex ? null : handles[index], byIndex ? index : (int?)null, numbers, 0, null, null, new ScanBudget(50000), new JArray(), true);
            return new JObject { ["key"] = DriveMotorDataRules.Key(host.Path, driveId), ["hardwarePath"] = host.Path, ["driveId"] = driveId,
                ["parameters"] = observed["snapshot"]["parameters"], ["sources"] = observed["parameterSources"],
                ["complete"] = observed["nextParameterOffset"]?.Type != JTokenType.Integer && !observed.Value<bool>("parameterScanTruncated") };
        }

        private static int[] DriveIntegers(JObject args, string name, int max, int maxCount)
        {
            if (args[name] == null || args[name].Type == JTokenType.Null) return null;
            var values = args[name] as JArray;
            if (values == null || values.Count == 0 || values.Count > maxCount || values.Any(v => v.Type != JTokenType.Integer || v.Value<long>() < 0 || v.Value<long>() > max))
                throw new BridgeException("InvalidRequest", name + " must list 1.." + maxCount + " integers from 0 to " + max + ".");
            return values.Select(v => v.Value<int>()).Distinct().ToArray();
        }

        // Every object's DriveObjectNumber in container order; null where Startdrive refuses it, with errors[i] the native error.
        private static int?[] DriveObjectNumbers(IList<DriveObject> objects, Exception[] errors)
        {
            var numbers = new int?[objects.Count];
            for (int i = 0; i < objects.Count; i++)
            {
                try { numbers[i] = objects[i].DriveObjectNumber; }
                catch (EngineeringTargetInvocationException error) { errors[i] = error; }
            }
            return numbers;
        }

        private static JObject ObserveDriveObject(DriveObject driveObject, HardwareEntry entry, JObject hostIdentity, string driveId, int? number, int? index, HashSet<int> numbers, int offset, int[] motors, int[] encoders, ScanBudget budget, JArray warnings, bool readParameters)
        {
            var telegrams = new JArray(); var ids = new HashSet<string>(StringComparer.Ordinal); bool telegramsComplete = true;
            try
            {
                foreach (var telegram in driveObject.Telegrams)
                {
                    if (telegrams.Count == 128 || !budget.Take()) { telegramsComplete = false; break; }
                    try { telegrams.Add(DriveTelegram(telegram, ids)); }
                    catch (Exception exception) { telegramsComplete = false; warnings.Add(InspectionWarning(entry.Path + "#" + driveId + "/telegrams", exception)); }
                }
            }
            catch (Exception exception) { telegramsComplete = false; warnings.Add(InspectionWarning(entry.Path + "#" + driveId + "/telegrams", exception)); }
            var parameters = new JArray(); var sources = new JObject(); int matched = 0, visited = 0; int? next = null; bool scanTruncated = false;
            var found = new HashSet<int>();
            try
            {
                foreach (var parameter in driveObject.Parameters)
                {
                    if (++visited > 50000) { scanTruncated = true; break; }
                    if (numbers != null && !numbers.Contains(parameter.Number)) continue;
                    found.Add(parameter.Number);
                    if (matched++ < offset) continue;
                    if (!budget.Take()) { next = matched - 1; break; }
                    var parameterRow = DriveParameterRow(parameter);
                    parameters.Add(parameterRow);
                    sources[parameterRow.Value<string>("name")] = DriveParameterSource(parameterRow, DriveMotorDataRules.FromParameters);
                }
            }
            catch (Exception exception) { scanTruncated = true; warnings.Add(InspectionWarning(entry.Path + "#" + driveId + "/parameters", exception)); }
            // A requested number that Parameters does not list (a display parameter, or one Startdrive does not count as
            // accessible) is read from ReadParameters, in one pass over it filtered like the Parameters scan (scalar and array
            // parameters alike). A number found in neither is listed missing; a ReadParameters scan Startdrive refuses is
            // reported with its exception type and never makes the drive coverage partial.
            var missing = new JArray(); string readError = null; bool readTruncated = false;
            var absent = numbers == null ? new HashSet<int>() : new HashSet<int>(numbers.Where(n => !found.Contains(n)));
            if (readParameters && absent.Count > 0 && next == null && !scanTruncated)
            {
                var readRows = DriveReadParameterRows(driveObject, absent, out readError, out readTruncated);
                foreach (var readRow in readRows)
                {
                    absent.Remove(readRow.Value<int>("number"));
                    if (matched++ < offset || next != null) continue;
                    if (!budget.Take()) { next = matched - 1; continue; }
                    parameters.Add(readRow);
                    sources[readRow.Value<string>("name")] = DriveParameterSource(readRow, DriveMotorDataRules.FromReadParameters);
                }
            }
            foreach (int absentNumber in absent.OrderBy(n => n)) missing.Add(absentNumber);
            var row = new JObject
            {
                ["driveObjectNumber"] = number,
                ["snapshot"] = new JObject { ["identity"] = DriveIdentity(hostIdentity, driveId), ["valueDomain"] = "offline",
                    ["parametersComplete"] = numbers == null && offset == 0 && next == null && !scanTruncated, ["parameters"] = parameters,
                    ["telegramsComplete"] = telegramsComplete, ["telegrams"] = telegrams },
                ["parameterSources"] = sources, ["parameterNumbersMissing"] = numbers == null ? null : missing,
                ["readParametersError"] = readError, ["readParametersScanTruncated"] = readTruncated,
                ["parameterOffset"] = offset, ["nextParameterOffset"] = next, ["parameterScanVisited"] = visited, ["parameterScanTruncated"] = scanTruncated,
                ["motorConfigurations"] = DriveConfigurations(driveObject, motors, true, budget),
                ["encoderConfigurations"] = DriveConfigurations(driveObject, encoders, false, budget)
            };
            if (index != null) row["driveObjectIndex"] = index;
            return row;
        }

        // The snapshot identity keeps the drive-profile-review v2 fields; where order number and firmware came from is in the drive row's identity.
        private static JObject DriveIdentity(JObject hostIdentity, string driveId)
        {
            string order = hostIdentity.Value<string>("orderNumber"), firmware = hostIdentity.Value<string>("firmware");
            return new JObject { ["driveId"] = driveId, ["family"] = null, ["orderNumber"] = order, ["firmware"] = firmware, ["parameterSet"] = null,
                ["unknownReason"] = "Drive family and parameter set are not exposed by drive_observe" + (order == null || firmware == null ? "; neither the hosting hardware item nor its parent items or device exposed OrderNumber/FirmwareVersion" : "") + "." };
        }

        private static JObject DriveParameterSource(JObject row, string source)
        {
            string name = row.Value<string>("name");
            bool candidate = DriveMotorDataRules.WriteCandidate(name, source, row["value"]?.Value<string>("kind"), DriveParameterProtected(row.Value<int>("number")), out string reason);
            return new JObject { ["kind"] = DriveMotorDataRules.Kind(name), ["source"] = source, ["offlineWriteCandidate"] = candidate, ["reason"] = reason };
        }

        // Every DriveObject.ReadParameters row (array elements included) whose number is wanted, shaped like a Parameters row,
        // in one bounded pass; Find(number, index) is not used because the index of a scalar parameter is not documented.
        private static List<JObject> DriveReadParameterRows(DriveObject driveObject, ISet<int> wanted, out string error, out bool truncated)
        {
            var rows = new List<JObject>(); error = null; truncated = false; int visited = 0;
            try
            {
                foreach (var parameter in driveObject.ReadParameters)
                {
                    if (++visited > 50000) { truncated = true; break; }
                    if (wanted.Contains(parameter.Number)) rows.Add(DriveReadParameterRow(parameter));
                }
            }
            catch (Exception exception) { error = exception.GetType().Name; }
            return rows;
        }

        private static JObject DriveReadParameterRow(ReadDriveParameter parameter)
        {
            string unit;
            try { unit = parameter.Unit; } catch (Exception) { unit = null; }
            return new JObject { ["name"] = parameter.Name, ["number"] = parameter.Number, ["arrayIndex"] = parameter.ArrayIndex, ["parentName"] = null,
                ["unit"] = unit, ["access"] = "unknown", ["value"] = DriveValueOf(() => parameter.Value, out _),
                ["metadata"] = new JObject { ["parameterText"] = DriveRead(() => parameter.ParameterText), ["arrayLength"] = DriveRead(() => parameter.ArrayLength),
                    ["minValue"] = DriveRead(() => DriveText(parameter.MinValue)), ["maxValue"] = DriveRead(() => DriveText(parameter.MaxValue)),
                    ["enumValues"] = DriveRead(() => parameter.EnumValueList == null ? null : new JObject(parameter.EnumValueList.Select(pair => new JProperty(pair.Key.ToString(CultureInfo.InvariantCulture), pair.Value)))) } };
        }

        private static string DriveAttribute(DeviceItem item, string name)
        {
            try { string text = item.GetAttribute(name) as string; return string.IsNullOrWhiteSpace(text) ? null : text; }
            catch (Exception) { return null; }
        }

        private static JObject DriveParameterRow(DriveParameter parameter)
        {
            string unit;
            try { unit = parameter.Unit; } catch (Exception) { unit = null; }
            return new JObject { ["name"] = parameter.Name, ["number"] = parameter.Number, ["arrayIndex"] = parameter.ArrayIndex, ["parentName"] = null,
                ["unit"] = unit, ["access"] = "unknown", ["value"] = DriveValue(parameter, out _),
                ["metadata"] = new JObject { ["parameterText"] = DriveRead(() => parameter.ParameterText), ["arrayLength"] = DriveRead(() => parameter.ArrayLength),
                    ["minValue"] = DriveRead(() => DriveText(parameter.MinValue)), ["maxValue"] = DriveRead(() => DriveText(parameter.MaxValue)),
                    ["enumValues"] = DriveRead(() => parameter.EnumValueList == null ? null : new JObject(parameter.EnumValueList.Select(pair => new JProperty(pair.Key.ToString(CultureInfo.InvariantCulture), pair.Value)))) } };
        }

        // Shaped as a drive-profile-review value: scalar, BICO reference or unavailable.
        private static JObject DriveValue(DriveParameter parameter, out object value) => DriveValueOf(() => parameter.Value, out value);

        private static JObject DriveValueOf(Func<object> read, out object value)
        {
            try { value = read(); }
            catch (Exception) { value = null; return new JObject { ["kind"] = "unavailable", ["reason"] = "Native value could not be read." }; }
            if (value is DriveParameter source)
            {
                string owner = null, name = null;
                try
                {
                    name = source.Name;
                    IEngineeringObject parent = source.Parent;
                    for (int depth = 0; depth < 4 && parent != null && !(parent is DriveObject) && !(parent is OnlineDriveObject); depth++) parent = parent.Parent;
                    if (parent is DriveObject driveObject) owner = "DO" + driveObject.DriveObjectNumber;
                    else if (parent is OnlineDriveObject onlineObject) owner = "DO" + onlineObject.DriveObjectNumber;
                }
                catch (Exception) { }
                return new JObject { ["kind"] = "reference", ["driveId"] = owner, ["parameterName"] = name,
                    ["reason"] = owner == null || name == null ? "BICO source owner or name could not be resolved." : null };
            }
            if (value == null) return new JObject { ["kind"] = "unavailable", ["reason"] = "Native value is null; for a BICO sink this can mean an inaccessible or invalid source." };
            var type = value.GetType();
            if (!(value is string || value is bool || value is decimal || type.IsPrimitive || type.IsEnum))
                return new JObject { ["kind"] = "unavailable", ["reason"] = "Non-scalar native value " + type.FullName + " is not serialized." };
            return new JObject { ["kind"] = "scalar", ["type"] = type.FullName, ["text"] = DriveText(value) };
        }

        private static string DriveText(object value) => value == null ? null
            : value is IFormattable formattable ? formattable.ToString(value is float || value is double ? "R" : null, CultureInfo.InvariantCulture) : value.ToString();

        private static JToken DriveRead(Func<JToken> read)
        {
            try { return read() ?? JValue.CreateNull(); }
            catch (Exception error) { return new JObject { ["readError"] = error.GetType().Name }; }
        }

        private static JObject DriveTelegram(Telegram telegram, HashSet<string> ids)
        {
            string type = telegram.Type.ToString(), id = type;
            for (int n = 2; !ids.Add(id); n++) id = type + "#" + n;
            var addresses = new JArray(); var addressIds = new HashSet<string>(StringComparer.Ordinal); bool complete = true;
            foreach (var address in telegram.Addresses)
            {
                if (addresses.Count == 16) { complete = false; break; }
                string io = address.IoType.ToString(), addressId = io;
                for (int n = 2; !addressIds.Add(addressId); n++) addressId = io + "#" + n;
                string direction = io == "Input" || io == "Output" ? io : null;
                addresses.Add(new JObject { ["id"] = addressId, ["plcPath"] = null, ["direction"] = DriveObjectRules.Text(direction), ["context"] = "Telegram.Addresses",
                    ["startAddress"] = address.StartAddress < 0 ? null : (int?)address.StartAddress, ["addressUnit"] = "byte",
                    ["length"] = address.Length < 0 ? null : (int?)address.Length, ["lengthUnit"] = "bit",
                    ["unknownReason"] = "PLC ownership is not resolved by drive_observe" + (direction == null ? "; IoType " + io + " is neither Input nor Output" : "") + "." });
            }
            return new JObject { ["id"] = id, ["type"] = type, ["number"] = telegram.TelegramNumber,
                ["inputBytes"] = telegram.GetSizeInBytes(AddressIoType.Input), ["outputBytes"] = telegram.GetSizeInBytes(AddressIoType.Output),
                ["addressesComplete"] = complete, ["addresses"] = addresses, ["unknownReason"] = DriveObjectRules.Text(complete ? null : "More than 16 addresses; capture is truncated.") };
        }

        // Dataset/encoder indices are caller-supplied: their ranges are not documented, so none are guessed.
        private static JArray DriveConfigurations(DriveObject driveObject, int[] numbers, bool motor, ScanBudget budget)
        {
            var result = new JArray();
            if (numbers == null) return result;
            HardwareProjection projection = null; string failure = null;
            try { projection = driveObject.GetService<DriveFunctionInterface>()?.HardwareProjection; }
            catch (Exception error) { failure = error.GetType().Name; }
            foreach (int number in numbers)
            {
                var row = new JObject { ["number"] = number };
                result.Add(row);
                if (projection == null) { row["status"] = failure == null ? "notExposed" : "readError"; row["error"] = failure; continue; }
                try
                {
                    ConfigurationEntryComposition[] sets; string[] names;
                    if (motor)
                    {
                        var configuration = projection.GetCurrentMotorConfiguration((ushort)number);
                        sets = configuration == null ? null : new[] { configuration.RequiredConfigurationEntries, configuration.OptionalConfigurationEntries };
                        names = new[] { "required", "optional" };
                    }
                    else
                    {
                        var configuration = projection.GetCurrentEncoderConfiguration((ushort)number);
                        sets = configuration == null ? null : new[] { configuration.RequiredConfigurationEntries, configuration.EncoderTypes };
                        names = new[] { "required", "encoderTypes" };
                    }
                    if (sets == null) { row["status"] = "null"; continue; }
                    var entries = new JArray();
                    for (int i = 0; i < sets.Length; i++)
                        foreach (var entry in sets[i])
                        {
                            if (!budget.Take()) break;
                            entries.Add(new JObject { ["composition"] = names[i], ["name"] = DriveRead(() => entry.Name), ["number"] = DriveRead(() => entry.Number),
                                ["value"] = DriveRead(() => DriveText(entry.Value)), ["unit"] = DriveRead(() => entry.Unit) });
                        }
                    row["status"] = budget.Truncated ? "truncated" : "observed"; row["entries"] = entries;
                }
                // Startdrive's message names the cause (such as "No motor type is defined"); the type name alone does not.
                catch (Exception error) { row["status"] = "readError"; row["error"] = error.GetType().Name; row["message"] = error.Message; }
            }
            return result;
        }

        // The parameters a scalar write must not touch: DriveWriteRules.Protected lists them and why.
        private static bool DriveParameterProtected(int number) => DriveWriteRules.Protected(number);

        // A limit Startdrive cannot read proves nothing, so it is null and RequireWithinLimits admits.
        private static object DriveLimit(Func<object> read)
        {
            try { return read(); } catch (Exception) { return null; }
        }

        // Every parameter value of the drive object by name (the written ones included), for the before/after diff of side effects.
        // Never throws: a failed or oversized read marks the snapshot incomplete instead of failing the write.
        private static Dictionary<string, JToken> CaptureDriveSnapshot(DriveObject driveObject, out bool complete)
        {
            var values = new Dictionary<string, JToken>(StringComparer.Ordinal); int visited = 0; complete = true;
            try
            {
                foreach (var parameter in driveObject.Parameters)
                {
                    if (++visited > 50000) { complete = false; break; }
                    values[parameter.Name] = DriveValue(parameter, out _);
                }
            }
            catch (Exception) { complete = false; }
            return values;
        }

        private DriveObject ChangeDriveObject(Project project, JObject payload) => ChangeDriveObject(project, payload, out _);

        // Prepare, apply and the change fingerprint each re-resolve the object by the payload's handle; identity joins the
        // fingerprint, so apply refuses StaleRevision when the object's identity changed since prepare.
        private DriveObject ChangeDriveObject(Project project, JObject payload, out JObject identity)
        {
            DriveObjectRules.Handle(payload);
            // drive_observe's discovery: a drive reached only through a device's Items association resolves as well.
            var host = DriveHostAt(project, payload);
            var objects = host.Container.DriveObjects.ToList();
            var numbers = DriveObjectNumbers(objects, new Exception[objects.Count]);
            int index = DriveObjectRules.Resolve(payload, numbers);
            var driveObject = objects[index];
            // Order number and firmware as drive_observe reports them: the nearest item (self, parent items, device) exposing them.
            var nearest = DriveHostIdentity(host.Item, host.Path);
            identity = DriveObjectRules.Identity(host.Path, numbers, index, nearest.Value<string>("orderNumber"), nearest.Value<string>("firmware"),
                DriveRead(() => driveObject.Parameters.Count));
            return driveObject;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JToken DriveObjectFingerprint(EngineeringChange change, Project project)
        {
            // A drive_parameter_set batch covers every item's drive object in item order.
            if (change.Kind == DriveParameterSetRules.Kind && DriveParameterSetRules.IsBatch(change.Payload))
                return new JArray(DriveParameterSetRules.Items(change.Payload).Select(item => { ChangeDriveObject(project, item.Payload, out var each); return (object)each; }).ToArray());
            ChangeDriveObject(project, change.Payload, out var identity);
            return identity;
        }

        // One drive object of a drive_parameter_set change, resolved and checked; nothing is written by building it.
        private sealed class DriveParameterSetPlan
        {
            internal DriveParameterSetRules.Item Item;
            internal DriveObject DriveObject;
            internal JObject Identity;
            internal JArray Rows, Preview;
            internal readonly HashSet<string> Names = new HashSet<string>(StringComparer.Ordinal);
            internal readonly List<DriveParameter> Targets = new List<DriveParameter>();
            internal readonly List<object> Values = new List<object>(), Befores = new List<object>();
            internal Dictionary<string, JToken> SideBefore;
            internal bool BeforeComplete;
        }

        // Every check of one item against the project as it is now: handle, exact names, protected numbers, scalar values,
        // expected values, conversion and declared limits. Apply (write=true) answers a changed value with PreviewStale.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private DriveParameterSetPlan DriveParameterSetPlanOf(Project project, DriveParameterSetRules.Item item, bool write)
        {
            var plan = new DriveParameterSetPlan { Item = item, Preview = new JArray() };
            plan.DriveObject = ChangeDriveObject(project, item.Payload, out plan.Identity);
            plan.Rows = item.Payload["parameters"] as JArray;
            if (plan.Rows == null || plan.Rows.Count == 0 || plan.Rows.Count > DriveParameterSetRules.MaxParameters)
                throw new BridgeException("InvalidRequest", "parameters must list 1.." + DriveParameterSetRules.MaxParameters + " drive parameters.");
            foreach (var token in plan.Rows)
            {
                var row = token as JObject;
                if (row == null || row.Count != 3 || row["expected"] == null || row["value"] == null) throw new BridgeException("InvalidRequest", "Each parameter needs exactly name, expected and value.");
                string name = ChangeText(row, "name", 256);
                if (!plan.Names.Add(name)) throw new BridgeException("InvalidRequest", "Duplicate drive parameter: " + name);
                var parameter = plan.DriveObject.Parameters.Find(name);
                if (parameter == null || !string.Equals(parameter.Name, name, StringComparison.Ordinal)) throw new BridgeException("ParameterNotFound", "No drive parameter has the exact name: " + name);
                if (DriveParameterProtected(parameter.Number)) throw new BridgeException("SafetyBoundary", "Safety Integrated, commissioning, reset, save and motor identification parameters require dedicated workflows: " + name + "." + DriveWriteRules.DedicatedRoute(parameter.Number));
                var current = DriveValue(parameter, out object before);
                if (current.Value<string>("kind") != "scalar") throw new BridgeException("UnsupportedParameterValue", "Only scalar drive parameter values can be written; BICO interconnections and unavailable values are refused: " + name);
                if (!JToken.DeepEquals(current, row["expected"]))
                    throw new BridgeException(write ? "PreviewStale" : "ExpectedValueMismatch", "The current value of " + name + " differs from expected; nothing was written.", new JObject { ["name"] = name, ["current"] = current });
                var converted = ConvertChangeValue(row["value"], before.GetType());
                // Every row is checked before the first write, so an out-of-range value cannot leave earlier rows written.
                DriveWriteRules.RequireWithinLimits(name, converted, DriveLimit(() => parameter.MinValue), DriveLimit(() => parameter.MaxValue));
                plan.Targets.Add(parameter); plan.Values.Add(converted); plan.Befores.Add(before);
                plan.Preview.Add(new JObject { ["name"] = name, ["number"] = parameter.Number, ["arrayIndex"] = parameter.ArrayIndex, ["before"] = current, ["after"] = row["value"].DeepClone() });
            }
            return plan;
        }

        // One item of a batch preview or readback: the item's index, payload handle and resolved driveId, then its rows.
        private static JObject DriveParameterSetItemRow(DriveParameterSetPlan plan, string rowsName, JToken rows)
        {
            string handle = DriveObjectRules.Handle(plan.Item.Payload);
            return new JObject { ["index"] = plan.Item.Index, ["hardwarePath"] = plan.Item.Payload["hardwarePath"].DeepClone(), [handle] = plan.Item.Payload[handle].DeepClone(),
                ["driveId"] = plan.Identity["driveId"].DeepClone(), [rowsName] = rows };
        }

        // Prepare (write=false) returns the preview; apply (write=true) rechecks every expected value, writes, then reads back.
        // A single payload returns its rows; a batch (payload.items, DriveParameterSetRules) returns one row per item. Every item
        // is checked before the first write, at prepare and again at apply, so one refused item refuses the whole change.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JToken DriveParameterSet(EngineeringChange change, Project project, bool write)
        {
            bool batch = DriveParameterSetRules.IsBatch(change.Payload);
            var plans = new List<DriveParameterSetPlan>();
            foreach (var item in DriveParameterSetRules.Items(change.Payload))
            {
                if (!batch) { plans.Add(DriveParameterSetPlanOf(project, item, write)); continue; }
                try { plans.Add(DriveParameterSetPlanOf(project, item, write)); }
                catch (Exception error) { throw BatchItemFailure(error, item.Index, write ? "The preflight of all items refused the change before any item was written." : "The whole change is refused; nothing was written."); }
            }
            if (batch)
            {
                DriveParameterSetRules.RequireDistinctObjects(plans.Select(plan => (plan.Item.Index, DriveParameterSetRules.ObjectKey(plan.Identity))).ToList());
                for (int i = 0; i < plans.Count; i++)
                    for (int j = i + 1; j < plans.Count; j++)
                        if (Equals(plans[i].DriveObject, plans[j].DriveObject))
                            throw new BridgeException("InvalidRequest", "items[" + plans[i].Item.Index + "] and items[" + plans[j].Item.Index + "] resolve to the same drive object; merge their parameters into one item. Nothing was written.");
            }
            if (!write) return batch ? new JArray(plans.Select(plan => (object)DriveParameterSetItemRow(plan, "parameterChanges", plan.Preview)).ToArray()) : (JToken)plans[0].Preview;
            // Every drive object is read whole before the first write of the batch and again after the last, so a parameter that
            // Startdrive recalculates on any of them because of any item's write is listed.
            foreach (var plan in plans) plan.SideBefore = CaptureDriveSnapshot(plan.DriveObject, out plan.BeforeComplete);
            // One compensating sequence over all rows of all items: a native failure restores every earlier write of the batch (best
            // effort) and still requires checkpoint recovery.
            var writes = plans.SelectMany(plan => Enumerable.Range(0, plan.Targets.Count).Select(row => (Plan: plan, Row: row))).ToList();
            CompensatingWrites.Apply(writes, w => w.Plan.Targets[w.Row].Value = w.Plan.Values[w.Row], w => w.Plan.Targets[w.Row].Value = w.Plan.Befores[w.Row],
                w => DriveParameterSetRules.RowLabel(w.Plan.Item, w.Plan.Rows[w.Row].Value<string>("name")));
            var readbacks = new List<JArray>();
            foreach (var plan in plans)
            {
                var result = new JArray();
                for (int i = 0; i < plan.Targets.Count; i++)
                {
                    var expected = new JObject { ["kind"] = "scalar", ["type"] = plan.Values[i].GetType().FullName, ["text"] = DriveText(plan.Values[i]) };
                    var actual = DriveValue(plan.Targets[i], out _);
                    if (!JToken.DeepEquals(expected, actual))
                        throw new BridgeException("MutationVerificationFailed", "Drive parameter readback differs from the request: " + DriveParameterSetRules.RowLabel(plan.Item, plan.Rows[i].Value<string>("name")),
                            batch ? new JObject { ["index"] = plan.Item.Index } : null);
                    result.Add(new JObject { ["name"] = plan.Rows[i].Value<string>("name"), ["value"] = actual });
                }
                readbacks.Add(result);
            }
            var sideEffects = plans.Select(plan =>
            {
                var after = CaptureDriveSnapshot(plan.DriveObject, out bool afterComplete);
                return DriveWriteRules.SideEffects(plan.SideBefore, after, plan.Names, plan.BeforeComplete && afterComplete);
            }).ToList();
            change.Readbacks.Add(batch
                ? new JObject { ["role"] = "drive-parameter-side-effects", ["items"] = new JArray(plans.Select((plan, i) => (object)DriveParameterSetItemRow(plan, "sideEffects", sideEffects[i])).ToArray()) }
                : new JObject { ["role"] = "drive-parameter-side-effects", ["sideEffects"] = sideEffects[0] });
            return batch ? new JArray(plans.Select((plan, i) => (object)DriveParameterSetItemRow(plan, "parameters", readbacks[i])).ToArray()) : (JToken)readbacks[0];
        }

        // Telegram rows of one drive object exactly as drive_observe reports them; a capture drive_observe would truncate refuses.
        private static JArray DriveTelegramRows(DriveObject driveObject)
        {
            var rows = new JArray(); var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var telegram in driveObject.Telegrams)
            {
                if (rows.Count == 128) throw new BridgeException("TraversalLimit", "The drive object has more than 128 telegrams.");
                var row = DriveTelegram(telegram, ids);
                if (!row.Value<bool>("addressesComplete")) throw new BridgeException("TraversalLimit", "A drive telegram has more than 16 addresses.");
                rows.Add(row);
            }
            return rows;
        }

        private static int DriveTelegramInteger(JObject payload, string name)
        {
            var token = payload[name];
            if (token?.Type != JTokenType.Integer || token.Value<long>() < 0 || token.Value<long>() > int.MaxValue) throw new BridgeException("InvalidRequest", name + " must be a nonnegative Int32.");
            return token.Value<int>();
        }

        // Prepare (write=false) returns the preview; apply (write=true) rechecks expected rows, writes once, then verifies telegram readback and address collisions.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveTelegramSet(EngineeringChange change, Project project, bool write)
        {
            var payload = change.Payload;
            var driveObject = ChangeDriveObject(project, payload, out var identity);
            string driveId = identity.Value<string>("driveId");
            string operation = ChangeText(payload, "operation", 16), typeName = ChangeText(payload, "telegramType", 32);
            if (Array.IndexOf(new[] { "change", "insert", "erase", "resize" }, operation) < 0) throw new BridgeException("InvalidRequest", "operation must be change, insert, erase or resize.");
            if (typeName == "SafetyTelegram") throw new BridgeException("SafetyBoundary", "Safety telegrams require a dedicated safety workflow.");
            // resize changes one channel's size through Startdrive's ChangeSize; a torque telegram is inserted by number and erased like the others.
            var allowed = operation == "change" ? new[] { "MainTelegram", "SupplementaryTelegram" } : operation == "resize" ? new[] { "MainTelegram", "SupplementaryTelegram", "AdditionalTelegram" }
                : new[] { "SupplementaryTelegram", "AdditionalTelegram", "TorqueTelegram" };
            if (Array.IndexOf(allowed, typeName) < 0) throw new BridgeException("UnsupportedCapability", operation + " supports telegramType " + string.Join(" or ", allowed) + ".");
            var type = (TelegramType)Enum.Parse(typeof(TelegramType), typeName);
            bool resize = operation == "resize", sized = !resize && type == TelegramType.AdditionalTelegram;
            var keys = new List<string> { "hardwarePath", DriveObjectRules.Handle(payload), "operation", "telegramType", "expectedTelegrams" };
            if (resize) keys.AddRange(new[] { "direction", "size", "keepOriginalAddress" });
            else if (operation != "erase") keys.AddRange(sized ? new[] { "inputSize", "outputSize" } : new[] { "telegramNumber" });
            if (payload.Count != keys.Count || keys.Any(key => payload[key] == null)) throw new BridgeException("InvalidRequest", operation + " " + typeName + " needs exactly: " + string.Join(", ", keys) + ".");
            int number = keys.Contains("telegramNumber") ? DriveTelegramInteger(payload, "telegramNumber") : 0;
            int inputSize = sized && operation == "insert" ? DriveTelegramInteger(payload, "inputSize") : 0, outputSize = sized && operation == "insert" ? DriveTelegramInteger(payload, "outputSize") : 0;
            var direction = AddressIoType.Input; int size = 0; bool keep = false;
            if (resize)
            {
                string channel = ChangeText(payload, "direction", 8);
                if (channel != "input" && channel != "output") throw new BridgeException("InvalidRequest", "direction must be input or output.");
                direction = channel == "input" ? AddressIoType.Input : AddressIoType.Output;
                size = DriveTelegramInteger(payload, "size");
                if (payload["keepOriginalAddress"].Type != JTokenType.Boolean) throw new BridgeException("InvalidRequest", "keepOriginalAddress must be true or false.");
                keep = payload.Value<bool>("keepOriginalAddress");
            }
            var before = DriveTelegramRows(driveObject);
            if (!JToken.DeepEquals(before, payload["expectedTelegrams"]))
                throw new BridgeException(write ? "PreviewStale" : "ExpectedValueMismatch", "The drive object's telegram rows differ from expectedTelegrams; nothing was written.", new JObject { ["current"] = before });
            var composition = driveObject.Telegrams;
            var targets = composition.Where(telegram => telegram.Type == type).ToArray();
            if (operation == "insert" ? targets.Length != 0 : targets.Length != 1)
                throw new BridgeException("AmbiguousTarget", operation == "insert" ? "insert requires that the drive object has no " + typeName + "." : operation + " requires exactly one " + typeName + " on the drive object.");
            if (operation == "change" && targets[0].TelegramNumber == number) throw new BridgeException("InvalidRequest", "telegramNumber equals the current number; nothing would change.");
            if (resize && targets[0].GetSizeInBytes(direction) == 2 * size) throw new BridgeException("InvalidRequest", "size equals the channel's current size; nothing would change.");
            // The other channel and the telegram number must stay as they are.
            // Sizes are PROFIdrive words (a main telegram resized to 4 reads back 8 bytes, 7 November); readback compares bytes, and
            // retains the native GetSize values beside them.
            int otherBytes = resize ? targets[0].GetSizeInBytes(direction == AddressIoType.Input ? AddressIoType.Output : AddressIoType.Input) : 0, resizedNumber = resize ? targets[0].TelegramNumber : 0;
            bool possible = operation == "erase" || (operation == "change" ? targets[0].CanChangeTelegram(number) : resize ? targets[0].CanChangeSize(direction, size, keep)
                : sized ? composition.CanInsertAdditionalTelegram(inputSize, outputSize) : type == TelegramType.TorqueTelegram ? composition.CanInsertTorqueTelegram(number)
                : composition.CanInsertSupplementaryTelegram(number));
            if (!possible) throw new BridgeException("TelegramChangeRefused", "Startdrive reports that this telegram " + operation + " is not possible on the drive object; nothing was written.");
            // Existing overlaps refuse before the checkpoint; the same check after the write then attributes any overlap to this change.
            var conflicts = DriveAddressConflicts(project, driveObject, driveId);
            if (conflicts.Count != 0) throw new BridgeException("AddressConflict", "The drive object's telegram addresses already overlap configured I/O; resolve that first. Nothing was written.", new JObject { ["conflicts"] = conflicts });
            if (!write) return new JObject { ["before"] = before, ["after"] = null,
                ["afterReason"] = "Startdrive assigns telegram addresses during the write; apply reads back every telegram row of the drive object and reports the address shift." };
            if (operation == "change") targets[0].TelegramNumber = number;
            else if (resize)
            {
                if (!targets[0].ChangeSize(direction, size, keep))
                    throw new BridgeException("MutationVerificationFailed", "Startdrive reported that ChangeSize did not complete after CanChangeSize allowed it. Restore the checkpoint before further changes.");
            }
            else if (operation == "erase") composition.EraseTelegram(type);
            else if (sized) composition.InsertAdditionalTelegram(inputSize, outputSize);
            else if (type == TelegramType.TorqueTelegram) composition.InsertTorqueTelegram(number);
            else composition.InsertSupplementaryTelegram(number);
            var after = DriveTelegramRows(driveObject);
            conflicts = DriveAddressConflicts(project, driveObject, driveId);
            var readback = new JObject { ["before"] = before, ["after"] = after, ["addressShift"] = DriveAddressShift(before, after), ["conflicts"] = conflicts };
            change.Readbacks.Add(new JObject { ["role"] = "drive-telegram-readback", ["telegrams"] = readback });
            // A fresh read: the composition taken before an insert does not list the new telegram (native run of 7 November).
            var found = driveObject.Telegrams.Where(telegram => telegram.Type == type).ToArray();
            Func<JArray, string> others = rows => string.Join("|", rows.Where(row => row.Value<string>("type") != typeName).Select(row => row.Value<string>("type") + ":" + row["number"]).OrderBy(text => text, StringComparer.Ordinal));
            if (found.Length == 1 && (resize || sized))
                readback["nativeSizes"] = new JObject { ["input"] = found[0].GetSize(AddressIoType.Input), ["output"] = found[0].GetSize(AddressIoType.Output),
                    ["inputBytes"] = found[0].GetSizeInBytes(AddressIoType.Input), ["outputBytes"] = found[0].GetSizeInBytes(AddressIoType.Output) };
            bool applied = operation == "erase" ? found.Length == 0 : found.Length == 1
                && (resize ? found[0].GetSizeInBytes(direction) == 2 * size && found[0].GetSizeInBytes(direction == AddressIoType.Input ? AddressIoType.Output : AddressIoType.Input) == otherBytes && found[0].TelegramNumber == resizedNumber
                    : sized ? found[0].GetSizeInBytes(AddressIoType.Input) == 2 * inputSize && found[0].GetSizeInBytes(AddressIoType.Output) == 2 * outputSize : found[0].TelegramNumber == number);
            // keepOriginalAddress: the resized telegram's address ranges keep their start bytes.
            if (applied && resize && keep)
            {
                Func<JArray, string> starts = rows => string.Join("|", rows.Where(row => row.Value<string>("type") == typeName).SelectMany(row => row["addresses"])
                    .Select(address => address.Value<string>("id") + ":" + address["startAddress"]).OrderBy(text => text, StringComparer.Ordinal));
                if (starts(before) != starts(after))
                    throw new BridgeException("MutationVerificationFailed", "keepOriginalAddress was requested, but the resized telegram's start addresses moved. Restore the checkpoint before further changes.");
            }
            if (!applied || others(before) != others(after))
                throw new BridgeException("MutationVerificationFailed", "Telegram readback differs from the request or another telegram changed type or number. Restore the checkpoint before further changes.");
            if (conflicts.Count != 0) throw new BridgeException("AddressConflict", "The changed telegram addresses overlap configured I/O. Restore the checkpoint before further changes.");
            return readback;
        }

        // Before/after start and length of every telegram address, keyed by telegram and address id; only differences are listed.
        private static JArray DriveAddressShift(JArray before, JArray after)
        {
            Func<JArray, Dictionary<string, JObject>> map = rows => rows.SelectMany(row => row["addresses"].Select(address => new { Key = row.Value<string>("id") + "/" + address.Value<string>("id"),
                Value = new JObject { ["startAddress"] = address["startAddress"].DeepClone(), ["length"] = address["length"].DeepClone() } })).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            var old = map(before); var current = map(after); var shift = new JArray();
            foreach (string key in old.Keys.Union(current.Keys).OrderBy(key => key, StringComparer.Ordinal))
            {
                old.TryGetValue(key, out var x); current.TryGetValue(key, out var y);
                if (JToken.DeepEquals(x, y)) continue;
                int? from = x?.Value<int?>("startAddress"), to = y?.Value<int?>("startAddress");
                shift.Add(new JObject { ["address"] = key, ["before"] = x, ["after"] = y, ["startShiftBytes"] = from.HasValue && to.HasValue ? (long?)to.Value - from.Value : null });
            }
            return shift;
        }

        // Same-IoType byte overlaps between the drive object's telegram ranges and every configured range; ranges sharing a
        // controller, or with no resolved controller, conflict. Unassigned (negative) or empty ranges occupy no I/O bytes.
        private JArray DriveAddressConflicts(Project project, DriveObject driveObject, string driveId)
        {
            var own = driveObject.Telegrams.SelectMany(telegram => telegram.Addresses).ToArray();
            var budget = new ScanBudget(50000);
            var others = new List<KeyValuePair<string, Address>>();
            foreach (var entry in DeviceItems(project, budget))
                foreach (var address in entry.Item.Addresses) { if (!budget.Take()) break; others.Add(new KeyValuePair<string, Address>(entry.Path, address)); }
            if (budget.Truncated) throw new BridgeException("TraversalLimit", "Address collision lookup is incomplete.");
            others.AddRange(own.Select(address => new KeyValuePair<string, Address>(driveId + "/telegrams", address)));
            var conflicts = new JArray();
            foreach (var mine in own)
            {
                int length = OfflineEvidence.IoBitLengthToByteLength(mine.Length);
                if (!OfflineEvidence.ValidIoByteRange(mine.StartAddress, length)) continue;
                var controllers = mine.AddressControllers.ToArray();
                foreach (var other in others)
                {
                    var address = other.Value;
                    int otherLength = OfflineEvidence.IoBitLengthToByteLength(address.Length);
                    if (address.IoType != mine.IoType || !OfflineEvidence.ValidIoByteRange(address.StartAddress, otherLength) || DriveSameAddress(mine, address)
                        || !OfflineEvidence.IoByteRangesOverlap(mine.StartAddress, length, address.StartAddress, otherLength)) continue;
                    var otherControllers = address.AddressControllers.ToArray();
                    if (controllers.Length != 0 && otherControllers.Length != 0 && !controllers.Any(controller => otherControllers.Any(controller.Equals))) continue;
                    conflicts.Add(new JObject { ["ioType"] = mine.IoType.ToString(), ["startAddress"] = mine.StartAddress, ["length"] = mine.Length,
                        ["otherPath"] = other.Key, ["otherStartAddress"] = address.StartAddress, ["otherLength"] = address.Length, ["lengthUnit"] = "bit",
                        ["ownerResolved"] = controllers.Length != 0 && otherControllers.Length != 0 });
                }
            }
            return conflicts;
        }

        // Telegram and device-item compositions may wrap one native range separately; equal parent, type, start and length identify it.
        private static bool DriveSameAddress(Address first, Address second) => first.Equals(second)
            || Equals(first.Parent, second.Parent) && first.IoType == second.IoType && first.StartAddress == second.StartAddress && first.Length == second.Length;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JArray DriveTelegramFingerprint(EngineeringChange change, Project project) => DriveTelegramRows(ChangeDriveObject(project, change.Payload));

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JToken DriveParameterFingerprint(EngineeringChange change, Project project)
        {
            // A batch covers every item's listed parameters in item order.
            if (DriveParameterSetRules.IsBatch(change.Payload))
                return new JArray(DriveParameterSetRules.Items(change.Payload).Select(item => (object)DriveParameterValues(project, item.Payload)).ToArray());
            return DriveParameterValues(project, change.Payload);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveParameterValues(Project project, JObject payload)
        {
            var driveObject = ChangeDriveObject(project, payload);
            var values = new JObject();
            foreach (var row in payload["parameters"].OfType<JObject>())
            {
                string name = row.Value<string>("name");
                var parameter = driveObject.Parameters.Find(name);
                values[name] = parameter == null ? null : DriveValue(parameter, out _);
            }
            return values;
        }
    }
}
