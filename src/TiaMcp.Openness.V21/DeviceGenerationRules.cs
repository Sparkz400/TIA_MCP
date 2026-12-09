#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // device_generation_change (#368): the pure decisions. The payload, the generation profile contract
    // (contracts/device-generation-profiles.v1.json), the firmware order of two catalog identifiers and the comparison of the
    // configuration captured before and after the change. OpennessSession.DeviceGeneration.cs does the native work.
    internal static class DeviceGenerationRules
    {
        internal const string Kind = "device_generation_change";
        internal const string Schema = "device-generation-profiles.v1";
        internal const string InPlace = "inPlace", Recreate = "recreate";

        // What a generation change can lose. Every class with a difference after the change must be listed in acceptLoss.
        internal static readonly string[] LossClasses = { "deviceItems", "driveObjects", "parameters", "bico", "telegrams", "addresses", "network", "ports", "safetyDestination" };

        private static readonly string[] PayloadKeys = { "hardwarePath", "targetTypeIdentifier", "route", "profileId", "unprofiledAcknowledged", "acceptLoss" };
        private static readonly ContractDocument Contract = new ContractDocument("Device generation profiles");
        private static readonly Regex Identifier = new Regex(@"^OrderNumber:(?<mlfb>[^/]+)/(?<firmware>V?\d+(\.\d+){0,3})(/(?<type>[^/]+))?$", RegexOptions.CultureInvariant);
        private static readonly Regex ParameterNumber = new Regex(@"^[prc](?<number>\d+)", RegexOptions.CultureInvariant);

        internal sealed class Request
        {
            internal string DevicePath, TargetTypeIdentifier, Route, ProfileId;
            internal bool UnprofiledAcknowledged;
            internal string[] AcceptLoss;
        }

        internal static Request Parse(JObject payload)
        {
            if (payload == null) throw new BridgeException("InvalidRequest", "payload must be an object.");
            var unknown = payload.Properties().Select(p => p.Name).Where(name => Array.IndexOf(PayloadKeys, name) < 0).ToArray();
            if (unknown.Length != 0) throw new BridgeException("InvalidRequest", Kind + " accepts only " + string.Join(", ", PayloadKeys) + "; unknown: " + string.Join(", ", unknown) + ".");
            var request = new Request
            {
                DevicePath = Text(payload, "hardwarePath", 4096, true),
                TargetTypeIdentifier = Text(payload, "targetTypeIdentifier", 256, true),
                Route = Text(payload, "route", 16, false),
                ProfileId = Text(payload, "profileId", 128, false),
                UnprofiledAcknowledged = Flag(payload, "unprofiledAcknowledged")
            };
            if (request.Route != null && request.Route != InPlace && request.Route != Recreate) throw new BridgeException("InvalidRequest", "route must be inPlace or recreate.");
            if (!request.DevicePath.StartsWith("/projects/", StringComparison.Ordinal) || request.DevicePath.Contains("/items/"))
                throw new BridgeException("InvalidRequest", "hardwarePath must be the exact device path from device_inventory (for example /projects/P/devices/Drive1), not a device item.");
            if (!Identifier.IsMatch(request.TargetTypeIdentifier))
                throw new BridgeException("InvalidRequest", "targetTypeIdentifier must be an exact catalog identifier OrderNumber:<order number>/<firmware>[/<drive type>] from hardware_catalog_search.");
            var loss = payload["acceptLoss"];
            if (loss == null || loss.Type == JTokenType.Null) request.AcceptLoss = Array.Empty<string>();
            else
            {
                if (!(loss is JArray rows) || rows.Count > LossClasses.Length || rows.Any(row => row.Type != JTokenType.String))
                    throw new BridgeException("InvalidRequest", "acceptLoss must list loss classes: " + string.Join(", ", LossClasses) + ".");
                request.AcceptLoss = rows.Select(row => (string)row).ToArray();
                var wrong = request.AcceptLoss.Where(name => Array.IndexOf(LossClasses, name) < 0).ToArray();
                if (wrong.Length != 0) throw new BridgeException("InvalidRequest", "Unknown acceptLoss class " + string.Join(", ", wrong) + "; known: " + string.Join(", ", LossClasses) + ".");
                if (request.AcceptLoss.Distinct(StringComparer.Ordinal).Count() != request.AcceptLoss.Length) throw new BridgeException("InvalidRequest", "acceptLoss lists a class twice.");
            }
            return request;
        }

        private static string Text(JObject payload, string name, int max, bool required)
        {
            var token = payload[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                if (required) throw new BridgeException("InvalidRequest", name + " is required.");
                return null;
            }
            string value = token.Type == JTokenType.String ? (string)token : throw new BridgeException("InvalidRequest", name + " must be a string.");
            if (string.IsNullOrWhiteSpace(value) || value.Length > max) throw new BridgeException("InvalidRequest", name + " must be a nonempty string of at most " + max + " characters.");
            return value;
        }

        private static bool Flag(JObject payload, string name)
        {
            var token = payload[name];
            if (token == null || token.Type == JTokenType.Null) return false;
            return token.Type == JTokenType.Boolean ? (bool)token : throw new BridgeException("InvalidRequest", name + " must be true or false.");
        }

        /// <summary>Order number, firmware and drive type of an OrderNumber:&lt;MLFB&gt;/&lt;firmware&gt;[/&lt;type&gt;] identifier; null when it does not follow
        /// that grammar (System:, GSD: or a catalog entry without firmware).</summary>
        internal static JObject Parts(string identifier)
        {
            var match = identifier == null ? null : Identifier.Match(identifier);
            if (match == null || !match.Success) return null;
            string firmware = match.Groups["firmware"].Value;
            return new JObject { ["orderNumber"] = match.Groups["mlfb"].Value, ["firmware"] = firmware, ["version"] = Version(firmware)?.ToString(),
                ["driveType"] = match.Groups["type"].Success ? match.Groups["type"].Value : null };
        }

        internal static Version Version(string firmware)
        {
            if (string.IsNullOrWhiteSpace(firmware)) return null;
            string text = firmware.TrimStart('V', 'v');
            if (!text.Contains(".")) text += ".0";
            return System.Version.TryParse(text, out var version) ? version : null;
        }

        /// <summary>sameFamily when order number and drive type are equal (a firmware step), otherwise crossGeneration. Refuses a target
        /// whose firmware is lower than the source's, and a target equal to the source.</summary>
        internal static string Step(string sourceIdentifier, string targetIdentifier)
        {
            if (string.Equals(sourceIdentifier, targetIdentifier, StringComparison.Ordinal))
                throw new BridgeException("InvalidRequest", "targetTypeIdentifier equals the source head module's type identifier; nothing would change.");
            var source = Parts(sourceIdentifier);
            if (source == null)
                throw new BridgeException("UnsupportedGeneration", "The source head module's type identifier " + sourceIdentifier + " carries no OrderNumber:<order number>/<firmware> grammar, so its firmware cannot be compared.");
            var target = Parts(targetIdentifier);
            var from = Version(source.Value<string>("firmware"));
            var to = Version(target.Value<string>("firmware"));
            if (from == null || to == null) throw new BridgeException("UnsupportedGeneration", "A firmware of the source or target identifier is not a dotted version.");
            if (to < from)
                throw new BridgeException("FirmwareDowngrade", "The target firmware " + target.Value<string>("firmware") + " is lower than the source firmware " + source.Value<string>("firmware") + "; a generation change never lowers firmware.",
                    new JObject { ["source"] = source, ["target"] = target });
            return source.Value<string>("orderNumber") == target.Value<string>("orderNumber") && source.Value<string>("driveType") == target.Value<string>("driveType") ? "sameFamily" : "crossGeneration";
        }

        /// <summary>The strictly validated profile document; any deviation throws, so a malformed contract refuses every change.</summary>
        internal static JObject ParseProfiles(string json)
        {
            var document = Contract.Load(json, Schema);
            Contract.Fields(document, "schemaVersion tiaVersion rule cells");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var pairs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cell in Contract.Objects(document, "cells"))
            {
                string outcome = Contract.Text(cell, "outcome");
                if (outcome != "accepted" && outcome != "refused") throw Contract.Invalid("A cell outcome is accepted or refused.");
                Contract.Fields(cell, "profileId family sourceTypeIdentifier targetTypeIdentifier route outcome requiresDcc expectedLosses observedDifferences evidenceId" + (outcome == "refused" ? " nativeRefusal" : ""));
                if (!ids.Add(Contract.Text(cell, "profileId"))) throw Contract.Invalid("Duplicate profileId.");
                Contract.Text(cell, "family"); Contract.Text(cell, "evidenceId");
                string route = Contract.Text(cell, "route");
                if (route != InPlace && route != Recreate) throw Contract.Invalid("route must be inPlace or recreate.");
                string source = Contract.Text(cell, "sourceTypeIdentifier"), target = Contract.Text(cell, "targetTypeIdentifier");
                if (Parts(source) == null || Parts(target) == null) throw Contract.Invalid("Type identifiers must follow OrderNumber:<order number>/<firmware>[/<type>].");
                if (!pairs.Add(source + "\n" + target + "\n" + route)) throw Contract.Invalid("Duplicate source/target/route cell.");
                if (cell["requiresDcc"]?.Type != JTokenType.Boolean) throw Contract.Invalid("requiresDcc must be a boolean.");
                if (!(cell["expectedLosses"] is JArray losses) || losses.Any(loss => loss.Type != JTokenType.String || Array.IndexOf(LossClasses, (string)loss) < 0)
                    || losses.Select(loss => (string)loss).Distinct().Count() != losses.Count)
                    throw Contract.Invalid("expectedLosses must list distinct loss classes.");
                if (!(cell["observedDifferences"] is JArray observed) || observed.Any(row => row.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)row)))
                    throw Contract.Invalid("observedDifferences lists the native readback's differences as text (empty when there were none).");
                if (outcome == "refused")
                {
                    var refusal = cell["nativeRefusal"] as JObject;
                    Contract.Fields(refusal, "code message");
                    Contract.Text(refusal, "code"); Contract.Text(refusal, "message");
                }
            }
            return document;
        }

        /// <summary>{admitted, profile} for an accepted cell or an acknowledged unprofiled pair, otherwise {admitted false, code, message, details}.</summary>
        internal static JObject Admit(JObject document, Request request, string sourceTypeIdentifier)
        {
            var cells = document["cells"].Children<JObject>().Where(row => row.Value<string>("sourceTypeIdentifier") == sourceTypeIdentifier && row.Value<string>("targetTypeIdentifier") == request.TargetTypeIdentifier).ToArray();
            if (request.ProfileId != null)
            {
                var named = document["cells"].Children<JObject>().FirstOrDefault(row => row.Value<string>("profileId") == request.ProfileId);
                if (named == null) return Refused("UnsupportedGeneration", "No generation profile has profileId " + request.ProfileId + ".", null);
                if (!cells.Contains(named)) return Refused("UnsupportedGeneration", "Profile " + request.ProfileId + " covers " + named.Value<string>("sourceTypeIdentifier") + " -> " + named.Value<string>("targetTypeIdentifier") + ", not this source and target.", named);
                cells = new[] { named };
            }
            var accepted = cells.Where(row => row.Value<string>("outcome") == "accepted" && (request.Route == null || row.Value<string>("route") == request.Route)).ToArray();
            string pair = sourceTypeIdentifier + " -> " + request.TargetTypeIdentifier;
            if (accepted.Length == 1)
                return new JObject { ["admitted"] = true, ["profile"] = Profile(accepted[0], "accepted") };
            if (accepted.Length > 1)
                return Refused("InvalidRequest", "Several accepted profiles cover " + pair + "; name one with profileId or route.", null);
            var refused = cells.FirstOrDefault(row => row.Value<string>("outcome") == "refused" && (request.Route == null || row.Value<string>("route") == request.Route));
            if (refused != null && !request.UnprofiledAcknowledged)
                return Refused("GenerationRouteRefused", "V21 refused the " + refused.Value<string>("route") + " route for " + pair + " (" + refused.Value<string>("evidenceId") + "): " +
                    refused["nativeRefusal"].Value<string>("message") + (cells.Any(row => row.Value<string>("outcome") == "accepted") ? " Another route is profiled; name it." : " Nothing was prepared."), refused);
            if (!request.UnprofiledAcknowledged)
                return Refused("UnsupportedGeneration", "No recorded generation profile covers " + pair + (request.Route == null ? "" : " with route " + request.Route) +
                    ". Profiled cells are listed by tia_capabilities (change.device_generation_change). Set unprofiledAcknowledged true together with an explicit route to let Siemens validate the change; every difference is then still compared after the write and needs acceptLoss.", null);
            if (request.Route == null)
                return Refused("InvalidRequest", "An unprofiled generation change needs an explicit route (inPlace or recreate).", null);
            return new JObject { ["admitted"] = true, ["profile"] = new JObject { ["profileId"] = null, ["outcome"] = "unprofiled", ["route"] = request.Route,
                ["sourceTypeIdentifier"] = sourceTypeIdentifier, ["targetTypeIdentifier"] = request.TargetTypeIdentifier, ["requiresDcc"] = false, ["expectedLosses"] = new JArray(), ["observedDifferences"] = new JArray(), ["evidenceId"] = null } };
        }

        private static JObject Profile(JObject cell, string outcome)
        {
            var profile = (JObject)cell.DeepClone();
            profile["outcome"] = outcome;
            return profile;
        }

        private static JObject Refused(string code, string message, JObject cell) =>
            new JObject { ["admitted"] = false, ["code"] = code, ["message"] = message, ["details"] = cell == null ? new JObject() : Profile(cell, cell.Value<string>("outcome")) };

        /// <summary>The profiled cells as tia_capabilities lists them.</summary>
        internal static JArray CellSummary(JObject document) => new JArray(document["cells"].Children<JObject>().Select(cell => new JObject
        {
            ["profileId"] = cell["profileId"].DeepClone(), ["family"] = cell["family"].DeepClone(), ["route"] = cell["route"].DeepClone(), ["outcome"] = cell["outcome"].DeepClone(),
            ["sourceTypeIdentifier"] = cell["sourceTypeIdentifier"].DeepClone(), ["targetTypeIdentifier"] = cell["targetTypeIdentifier"].DeepClone(),
            ["expectedLosses"] = cell["expectedLosses"].DeepClone(), ["observedDifferences"] = cell["observedDifferences"].DeepClone(), ["evidenceId"] = cell["evidenceId"].DeepClone()
        }));

        /// <summary>Loss classes the preview already knows: the profile's expected losses, and safetyDestination when the device carries
        /// PROFIsafe data (safety telegrams and F-destinations are never written by this kind).</summary>
        internal static string[] PredictedLosses(JObject profile, bool safetyData)
        {
            var classes = new HashSet<string>(profile["expectedLosses"].Select(token => (string)token), StringComparer.Ordinal);
            if (safetyData) classes.Add("safetyDestination");
            return LossClasses.Where(classes.Contains).ToArray();
        }

        /// <summary>The configured-hardware preservation manifest: the selected device's rows are replaced by its rows after the change
        /// (its own readback compares them); every other row must stay exactly as it was.</summary>
        internal static void ExpectChanged(JObject payload, JArray before, JArray after, JArray expected)
        {
            string device = payload.Value<string>("hardwarePath");
            bool Under(string path) => path == device || path.StartsWith(device + "/", StringComparison.Ordinal);
            if (!before.OfType<JObject>().Any(row => Under(row.Value<string>("path"))))
                throw new BridgeException("MutationVerificationFailed", "The device " + device + " had no rows in the manifest before the change.");
            foreach (var row in expected.OfType<JObject>().Where(row => Under(row.Value<string>("path"))).ToArray()) row.Remove();
            foreach (var row in after.OfType<JObject>().Where(row => Under(row.Value<string>("path")))) expected.Add(row.DeepClone());
        }

        /// <summary>Refuses when a predicted loss class is not in acceptLoss, before anything is written.</summary>
        internal static void RequirePredictedAccepted(string[] predicted, string[] acceptLoss)
        {
            var missing = predicted.Where(name => Array.IndexOf(acceptLoss, name) < 0).ToArray();
            if (missing.Length != 0)
                throw new BridgeException("LossNotAcknowledged", "The preview predicts losses of class " + string.Join(", ", missing) + "; list each in acceptLoss after reviewing preview.generationChange.delta, or nothing changes.",
                    new JObject { ["predictedLosses"] = new JArray(predicted), ["acceptLoss"] = new JArray(acceptLoss), ["missing"] = new JArray(missing) });
        }

        /// <summary>The parameter number of a name such as p1080[0] or r18; null for another name.</summary>
        internal static int? Number(string name)
        {
            var match = name == null ? null : ParameterNumber.Match(name);
            return match != null && match.Success && int.TryParse(match.Groups["number"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : (int?)null;
        }

        /// <summary>True for an adjustable (p, or c for a command data set) parameter name; display (r) parameters are never compared or transferred.</summary>
        internal static bool Adjustable(string name) => name != null && (name.StartsWith("p", StringComparison.Ordinal) || name.StartsWith("c", StringComparison.Ordinal)) && Number(name) != null;

        /// <summary>The p-parameters of the source that a recreate route writes to the new drive object: scalar values that differ from the
        /// new object's and are not protected (DriveWriteRules.Protected); BICO rows are listed separately. Rows absent on the target or
        /// protected are notTransferred.</summary>
        internal static JObject TransferPlan(IReadOnlyDictionary<string, JToken> source, IReadOnlyDictionary<string, JToken> target)
        {
            var scalar = new JArray(); var bico = new JArray(); var absent = new JArray(); var protectedRows = new JArray(); int equal = 0;
            foreach (var name in source.Keys.Where(Adjustable).OrderBy(key => key, StringComparer.Ordinal))
            {
                var value = source[name] as JObject;
                if (!target.TryGetValue(name, out var current)) { absent.Add(name); continue; }
                if (JToken.DeepEquals(value, current)) { equal++; continue; }
                if (DriveWriteRules.Protected(Number(name).Value)) { protectedRows.Add(new JObject { ["name"] = name, ["source"] = value?.DeepClone(), ["target"] = current?.DeepClone() }); continue; }
                string kind = value?.Value<string>("kind");
                if (kind == "scalar") scalar.Add(name);
                else if (kind == "reference") bico.Add(name);
                else absent.Add(name);
            }
            return new JObject { ["scalar"] = scalar, ["bico"] = bico, ["equal"] = equal, ["notTransferred"] = new JObject { ["absentOnTarget"] = absent, ["protected"] = protectedRows } };
        }

        /// <summary>Every difference between the configuration captured before and after, by loss class. The head module's type identifier
        /// is expected to change to targetTypeIdentifier; items that are present on both sides with another type identifier are listed as
        /// retyped (their addresses, network and ports are compared on their own); added items, drive objects and parameters are listed
        /// but are no loss. Parameters are compared only when both captures are complete.</summary>
        internal static JObject Compare(JObject before, JObject after, string headPath, string targetTypeIdentifier, int cap = 200)
        {
            var differences = LossClasses.ToDictionary(name => name, name => new JArray(), StringComparer.Ordinal);
            var counts = LossClasses.ToDictionary(name => name, name => 0, StringComparer.Ordinal);
            void Add(string loss, JObject row) { if (counts[loss]++ < cap) differences[loss].Add(row); }
            var retyped = new JArray(); var addedItems = new JArray(); var addedObjects = new JArray(); int addedParameters = 0;

            var itemsBefore = (JObject)before["items"]; var itemsAfter = (JObject)after["items"];
            foreach (var item in itemsBefore.Properties())
            {
                var other = itemsAfter[item.Name] as JObject;
                if (other == null) { Add("deviceItems", new JObject { ["path"] = item.Name, ["change"] = "removed", ["before"] = item.Value["typeIdentifier"]?.DeepClone() }); continue; }
                string typeBefore = item.Value.Value<string>("typeIdentifier"), typeAfter = other.Value<string>("typeIdentifier");
                if (item.Name == headPath)
                {
                    if (typeAfter != targetTypeIdentifier) Add("deviceItems", new JObject { ["path"] = item.Name, ["change"] = "headModuleType", ["expected"] = targetTypeIdentifier, ["after"] = typeAfter });
                }
                else if (typeBefore != typeAfter) retyped.Add(new JObject { ["path"] = item.Name, ["before"] = typeBefore, ["after"] = typeAfter });
                if (!JToken.DeepEquals(item.Value["addresses"], other["addresses"]))
                    Add("addresses", new JObject { ["path"] = item.Name, ["before"] = item.Value["addresses"]?.DeepClone(), ["after"] = other["addresses"]?.DeepClone() });
            }
            foreach (var item in itemsAfter.Properties().Where(p => itemsBefore[p.Name] == null)) addedItems.Add(new JObject { ["path"] = item.Name, ["typeIdentifier"] = item.Value["typeIdentifier"]?.DeepClone() });

            CompareKeyed((JObject)before["network"], (JObject)after["network"], "network", Add);
            CompareKeyed((JObject)before["ports"], (JObject)after["ports"], "ports", Add);
            CompareKeyed((JObject)before["safety"], (JObject)after["safety"], "safetyDestination", Add);

            var objectsBefore = (JObject)before["driveObjects"]; var objectsAfter = (JObject)after["driveObjects"];
            bool parametersComplete = true;
            foreach (var entry in objectsBefore.Properties())
            {
                var x = (JObject)entry.Value; var y = objectsAfter[entry.Name] as JObject;
                if (y == null) { Add("driveObjects", new JObject { ["driveObject"] = entry.Name, ["change"] = "removed" }); continue; }
                CompareTelegrams(entry.Name, (JArray)x["telegrams"], (JArray)y["telegrams"], Add);
                if (x.Value<bool>("parametersComplete") != true || y.Value<bool>("parametersComplete") != true) { parametersComplete = false; continue; }
                var px = (JObject)x["parameters"]; var py = (JObject)y["parameters"];
                foreach (var parameter in px.Properties().Where(p => Adjustable(p.Name)))
                {
                    var value = py[parameter.Name];
                    if (value == null) { Add("parameters", new JObject { ["driveObject"] = entry.Name, ["name"] = parameter.Name, ["change"] = "removed", ["before"] = parameter.Value.DeepClone() }); continue; }
                    if (JToken.DeepEquals(parameter.Value, value)) continue;
                    bool reference = parameter.Value.Value<string>("kind") == "reference" || value.Value<string>("kind") == "reference";
                    Add(reference ? "bico" : "parameters", new JObject { ["driveObject"] = entry.Name, ["name"] = parameter.Name, ["change"] = "changed", ["before"] = parameter.Value.DeepClone(), ["after"] = value.DeepClone() });
                }
                addedParameters += py.Properties().Count(p => Adjustable(p.Name) && px[p.Name] == null);
            }
            foreach (var entry in objectsAfter.Properties().Where(p => objectsBefore[p.Name] == null)) addedObjects.Add(entry.Name);

            var lost = new JArray(LossClasses.Where(name => counts[name] > 0));
            return new JObject
            {
                ["lossClasses"] = lost,
                ["counts"] = new JObject(LossClasses.Select(name => new JProperty(name, counts[name]))),
                ["differences"] = new JObject(LossClasses.Where(name => counts[name] > 0).Select(name => new JProperty(name, differences[name]))),
                ["listedPerClass"] = cap,
                ["parametersCompared"] = parametersComplete,
                ["retypedItems"] = retyped, ["addedItems"] = addedItems, ["addedDriveObjects"] = new JArray(addedObjects), ["addedParameters"] = addedParameters
            };
        }

        private static void CompareKeyed(JObject before, JObject after, string loss, Action<string, JObject> add)
        {
            foreach (var key in before.Properties().Select(p => p.Name).Union(after.Properties().Select(p => p.Name)).OrderBy(name => name, StringComparer.Ordinal))
            {
                var x = before[key]; var y = after[key];
                // A key that appears only after the change (a new interface or port of the target) with nothing configured is no loss.
                if (x == null && Empty(y)) continue;
                if (!JToken.DeepEquals(x, y)) add(loss, new JObject { ["path"] = key, ["before"] = x?.DeepClone(), ["after"] = y?.DeepClone() });
            }
        }

        private static bool Empty(JToken token) => token == null || token.Type == JTokenType.Null || token is JArray array && array.Count == 0;

        private static void CompareTelegrams(string driveObject, JArray before, JArray after, Action<string, JObject> add)
        {
            string Shape(JToken row) => row.Value<string>("id") + ":" + row["number"] + ":" + row["inputBytes"] + "/" + row["outputBytes"];
            var x = before.Select(Shape).ToArray(); var y = after.Select(Shape).ToArray();
            if (!x.SequenceEqual(y, StringComparer.Ordinal)) add("telegrams", new JObject { ["driveObject"] = driveObject, ["before"] = new JArray(x), ["after"] = new JArray(y) });
            string Addresses(JToken rows) => string.Join("|", rows.SelectMany(row => row["addresses"].Select(address => row.Value<string>("id") + "/" + address.Value<string>("id") + "@" + address["startAddress"] + "+" + address["length"])));
            if (Addresses(before) != Addresses(after)) add("addresses", new JObject { ["driveObject"] = driveObject, ["before"] = Addresses(before), ["after"] = Addresses(after) });
        }

        /// <summary>Fails with MutationVerificationFailed when a loss class with differences is not in acceptLoss.</summary>
        internal static void RequireAccepted(JObject comparison, string[] acceptLoss)
        {
            var unaccepted = comparison["lossClasses"].Select(token => (string)token).Where(name => Array.IndexOf(acceptLoss, name) < 0).ToArray();
            if (unaccepted.Length != 0)
                throw new BridgeException("MutationVerificationFailed", "The configuration read back after the generation change differs in " + string.Join(", ", unaccepted.Select(name => name + " (" + comparison["counts"][name] + ")")) +
                    ", which acceptLoss does not list. Restore the checkpoint with change_restore.", new JObject { ["unacceptedLossClasses"] = new JArray(unaccepted), ["comparison"] = comparison.DeepClone() });
            if (comparison.Value<bool>("parametersCompared") != true && Array.IndexOf(acceptLoss, "parameters") < 0)
                throw new BridgeException("MutationVerificationFailed", "A drive object's parameters could not be read completely before or after the change, so their preservation is unproven; acceptLoss must list parameters. Restore the checkpoint with change_restore.",
                    new JObject { ["comparison"] = comparison.DeepClone() });
        }

        internal const string FingerprintScope = " device_generation_change additionally covers the selected device: its name, head module name and type identifier, every device item's type identifier, position and addresses, the network identity of its interfaces, its port partners, its PROFIsafe destination attributes and, per drive object, its telegram rows and a hash of all its parameter values.";
    }
}
