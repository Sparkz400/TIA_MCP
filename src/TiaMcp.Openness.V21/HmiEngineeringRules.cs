using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Model
{
    /// <summary>What a caller can do after an HmiPreservationUnavailable refusal. Added to a copy of the refusal's details
    /// (the capture manifest or gate evidence), which stay as captured. Every refusal happens before any write.</summary>
    internal static class HmiPreservationRemediation
    {
        internal const string Gate = "No change was made. hmi_capabilities lists the operations admitted for this HMI profile, and the gate in these details names this operation and why it is closed. A closed operation cannot be forced: use a change kind that admits the edit on this profile, or make the edit in TIA.";
        internal const string CaptureFailed = "No change was made. The preservation capture of the HMI failed natively (nativeFailure in these details). Read the HMI with hmi_inspect, check in TIA that the device opens and is consistent, then call change_prepare again; a failure that repeats on a consistent project is a limit of this HMI family's native export.";
        internal const string CoverageGaps = "No change was made. hmi_content_fingerprint on the same target reports the capture's coverage and what is missing beyond the notes this change kind accepts. Resolve the typed read errors hmi_inspect shows, then call change_prepare again; an HMI of the other family is not covered by this kind.";
        internal const string CompleteCoverage = "No change was made. hmi_engineering needs complete native preservation coverage, which V21 does not provide for this HMI. Use the dedicated change kind for the edit where one is admitted (hmi_capabilities lists them per HMI profile), or make the edit in TIA.";
        internal const string ManifestWrite = "No change was made. The capture failed and its manifest could not be written: check free space and write access of the Host artifact directory, then call change_prepare again.";

        internal static JObject With(JObject details, string remediation)
        {
            var copy = details == null ? new JObject() : (JObject)details.DeepClone();
            copy["remediation"] = remediation;
            return copy;
        }
    }

    internal static class HmiEngineeringRules
    {
        private static readonly string[] PermittedRequestFields = new[] { "schemaVersion", "operation", "target", "expectedContentHash", "properties", "name", "dataType", "placement", "bindings", "connection", "plcTag", "xml", "composition", "itemType", "eventType", "script", "additionalScreens", "inputReference", "acquisitionCycle" };
        private static readonly string[] SizeFields = new[] { "Width", "Height" };
        internal static readonly string[] Operations = { "scalar_property_set", "existing_binding_set", "tag_create", "item_properties_set", "item_place", "explicit_binding_set", "external_tag_create", "classic_xml_import", "connection_create", "object_create", "object_properties_set",
            "screen_create", "item_create", "dynamization_set", "event_handler_set", "classic_tag_table_create", "classic_tag_add" };
        // The operations that carry a complete native Classic export document in xml.
        internal static readonly string[] XmlOperations = { "classic_xml_import", "classic_tag_table_create" };
        // The operations that import a whole Classic tag-table document: they capture and recover as tag-table imports.
        internal static readonly string[] TagTableDocumentOperations = { "classic_xml_import", "classic_tag_table_create", "classic_tag_add" };
        private static readonly string[] ScreenOperations = { "screen_create", "item_create", "dynamization_set", "event_handler_set" };
        // Each documents typed Left/Top (Int32) and Width/Height (UInt32) setters in V21.
        internal static readonly string[] ItemTypes = { "HmiRectangle", "HmiText", "HmiButton", "HmiIOField", "HmiBar", "HmiGauge", "HmiSlider", "HmiToggleSwitch" };
        internal static readonly string[] DynamizedProperties = { "ProcessValue", "Visible", "Enabled" };
        internal const int MaxScriptLength = 16384;
        // Documented typed V21 setters per Unified composition. Tag, alarm-class and screen names are
        // resolved natively at prepare; Part.Property addresses a documented part's setter.
        internal static readonly Dictionary<string, string[]> FamilyProperties = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["DiscreteAlarms"] = new[] { "RaisedStateTag", "RaisedStateTagBitNumber", "TriggerMode", "AlarmClass", "Priority", "Origin", "Area" },
            ["AnalogAlarms"] = new[] { "RaisedStateTag", "Condition", "AlarmClass", "Priority", "Origin", "Area" },
            ["DataLogs"] = new[] { "Settings.LogMaxSize", "Settings.StorageFolder" },
            ["AlarmLogs"] = new[] { "Settings.LogMaxSize", "Settings.StorageFolder" },
            ["RuntimeSettings"] = new[] { "StartScreen", "ScreenResolution" }
        };
        private static readonly Dictionary<string, long> IntegerProperties = new Dictionary<string, long>(StringComparer.Ordinal)
            { ["RaisedStateTagBitNumber"] = 63, ["Priority"] = byte.MaxValue, ["Settings.LogMaxSize"] = uint.MaxValue };
        private static readonly string[] PrimitiveTypes = { "Bool", "Byte", "Word", "DWord", "LWord", "SInt", "USInt", "Int", "UInt", "DInt", "UDInt", "LInt", "ULInt", "Real", "LReal" };
        // Kinds that carry named operations past the closed gate (text-list precedent): family, operations, production profiles (those
        // whose native qualification passed: local.hmi.classic-import.*.20261101, local.hmi.external-tag.*.20261101) and the profiles a
        // qualification Host may admit in a project its own worker retrieved or created. hmi_screen_create: local.hmi.screen-create.*.20261102; hmi_dynamization_create: local.hmi.dynamization.*.20261102.
        private static readonly Dictionary<string, (string Family, string[] Operations, string[] Profiles, string[] QualificationProfiles)> Kinds =
            new Dictionary<string, (string, string[], string[], string[])>(StringComparer.Ordinal)
        {
            // Explicitly bounded screen workflow, separate from the whole-HMI import contract.
            ["hmi_classic_import"] = ("classic", new[] { "classic_xml_import", "scalar_property_set", "classic_tag_table_create", "classic_tag_add" }, new[] { "classic-comfort", "classic-rt-advanced", "classic-basic" }, new[] { "classic-comfort", "classic-rt-advanced", "classic-basic" }),
            ["hmi_classic_screen_edit"] = ("classic", new[] { "classic_xml_import" }, new[] { "classic-rt-advanced" }, new[] { "classic-rt-advanced" }),
            ["hmi_external_tag_create"] = ("unified", new[] { "external_tag_create" }, new[] { "unified-comfort", "unified-pc" }, new[] { "unified-comfort", "unified-pc" }),
            // Graphics: a new screen (size copied from an existing one) and allowlisted items within a screen's rectangle.
            ["hmi_screen_create"] = ("unified", new[] { "screen_create", "item_create" }, new[] { "unified-comfort", "unified-pc" }, new[] { "unified-comfort", "unified-pc" }),
            // Binding: one new tag dynamization of an item property (ProcessValue, or Visible/Enabled by a Bool tag); PLC-backed tags need the proven owner.
            ["hmi_dynamization_create"] = ("unified", new[] { "dynamization_set" }, new[] { "unified-comfort", "unified-pc" }, new[] { "unified-comfort", "unified-pc" }),
            // Scripts: one new event handler of a screen or item, its untrusted script stored with CRLF line ends and never executed.
            ["hmi_event_handler_create"] = ("unified", new[] { "event_handler_set" }, new[] { "unified-comfort", "unified-pc" }, new[] { "unified-comfort", "unified-pc" })
        };
        // An operation added to a kind after the kind's qualification is admitted in production only on the profiles its own native run
        // covered; on the kind's other production profiles it needs a qualification Host. classic_tag_table_create: owned
        // RT Advanced station fixture, 8 December 2026 (docs/verification/classic-station-screen-20261208.md). classic_tag_add writes
        // through the classic_xml_import route of a tag table (Import(Override), exact readback) with a document cloned from a captured
        // tag; the operation itself has no native run yet (docs/guides/hmi-engineering.md#adding-one-plc-tag-classic_tag_add).
        private static readonly Dictionary<string, string[]> OperationProductionProfiles = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["hmi_classic_import/classic_tag_table_create"] = new[] { "classic-rt-advanced" },
            ["hmi_classic_import/classic_tag_add"] = new[] { "classic-rt-advanced" }
        };
        private static string[] ProductionProfiles(string kind, string operation, string[] kindProfiles)
            => OperationProductionProfiles.TryGetValue(kind + "/" + operation, out var profiles) ? profiles : kindProfiles;
        // The profiles --hmi-change-qualification may name; each kind admits only its own.
        internal static readonly string[] QualificationProfiles = Kinds.Values.SelectMany(k => k.QualificationProfiles).Distinct().ToArray();
        // hmi_classic_import imports only these whole objects; templates, popups, slide-ins, global elements and the rest stay closed.
        // classic_tag_table_create names an existing tag table as target: the new table is created beside it, in the same folder.
        internal static readonly string[] ClassicImportTypes = { "Siemens.Engineering.Hmi.Screen.Screen", "Siemens.Engineering.Hmi.Tag.TagTable" };
        // hmi_classic_screen_edit imports these through their owning composition (V21 user folders derive from the root folders).
        internal static readonly string[] ClassicScreenEditTypes = { "Siemens.Engineering.Hmi.Screen.Screen", "Siemens.Engineering.Hmi.Screen.ScreenTemplate", "Siemens.Engineering.Hmi.Screen.ScreenPopup" };
        internal const string ClassicTagTableType = "Siemens.Engineering.Hmi.Tag.TagTable";

        /// <summary>The target kinds each operation's native prepare accepts (its HmiTargetMismatch checks), so a wrong kind is refused
        /// before the minutes-long preservation capture. Only an explicit target.kind is checked here; a missing one keeps resolving natively.</summary>
        internal static string[] TargetKinds(string operation, string family)
        {
            switch (operation)
            {
                case "tag_create": case "external_tag_create": return new[] { "hmiTagTable" };
                case "connection_create": case "object_create": case "screen_create": return new[] { "hmiDevice" };
                case "object_properties_set": return new[] { "hmiAlarm", "hmiModelNode" };
                case "item_create": return new[] { "hmiScreen" };
                case "event_handler_set": return new[] { "hmiScreen", "hmiScreenItem" };
                case "classic_xml_import": return new[] { "hmiScreen", "hmiTagTable" };
                case "classic_tag_table_create": case "classic_tag_add": return new[] { "hmiTagTable" };
                case "scalar_property_set": return family == "classic" ? new[] { "hmiScreen" } : new[] { "hmiScreenItem" };
                case "item_properties_set": case "item_place": case "existing_binding_set": case "explicit_binding_set": case "dynamization_set":
                    return new[] { "hmiScreenItem" };
                default: throw new ArgumentException("Unknown HMI engineering operation.");
            }
        }

        internal static void RequireTargetKind(string operation, string family, string kind)
        {
            var kinds = TargetKinds(operation, family);
            if (!kinds.Contains(kind, StringComparer.Ordinal))
                throw new ArgumentException(operation + (operation == "scalar_property_set" ? " on a " + family + " HMI" : "") + " takes target.kind "
                    + string.Join(" or ", kinds) + " (an exact identity from hmi_inspect), not " + kind + ".");
        }

        internal static void RequireRequest(JObject payload)
        {
            if (payload == null || payload.Value<int?>("schemaVersion") != 1) throw new ArgumentException("HMI engineering requires payload.schemaVersion=1.");
            var permitted = new HashSet<string>(PermittedRequestFields, StringComparer.Ordinal);
            foreach (var property in payload.Properties())
                if (!permitted.Contains(property.Name)) throw new ArgumentException("Unsupported HMI engineering field: " + property.Name);
            string operation = Text(payload, "operation");
            if (!Operations.Contains(operation, StringComparer.Ordinal)) throw new ArgumentException("Unknown HMI engineering operation.");
            if (!XmlOperations.Contains(operation, StringComparer.Ordinal) && payload["xml"] != null) throw new ArgumentException("xml is not applicable to this operation.");
            // Recorded by the Host when it inlined xmlRef; hash-bound with the preview, never interpreted.
            if (payload["inputReference"] != null && (payload["xml"] == null || payload["inputReference"].Type != JTokenType.Object)) throw new ArgumentException("inputReference is recorded only with Host-inlined xml.");
            if (operation != "object_create" && payload["composition"] != null) throw new ArgumentException("composition is not applicable to this operation.");
            if (operation != "item_create" && payload["itemType"] != null) throw new ArgumentException("itemType is not applicable to this operation.");
            if (operation != "event_handler_set" && (payload["eventType"] != null || payload["script"] != null)) throw new ArgumentException("eventType and script are not applicable to this operation.");
            if (operation != "classic_tag_add" && payload["acquisitionCycle"] != null) throw new ArgumentException("acquisitionCycle is not applicable to this operation.");
            var target = payload["target"] as JObject ?? throw new ArgumentException("An exact HMI target identity is required.");
            HmiRecipeRules.RequireFamily(Text(target, "family"));
            if (ScreenOperations.Contains(operation) && Text(target, "family") != "unified")
                throw new ArgumentException(operation + " uses documented Unified screen compositions; Classic screens use classic_xml_import.");
            foreach (string key in new[] { "projectCopyId", "sessionGeneration", "hmiPath", "objectPath" }) Text(target, key, 4096);
            if (target.Value<string>("kind") is string targetKind) RequireTargetKind(operation, Text(target, "family"), targetKind);
            string hash = Text(payload, "expectedContentHash");
            if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c))) throw new ArgumentException("expectedContentHash must be the full native-content SHA-256; metadataRevision is insufficient.");
            if (operation == "tag_create")
            {
                HmiRecipeRules.RequireName(Text(payload, "name"), "name");
                if (!PrimitiveTypes.Contains(Text(payload, "dataType"), StringComparer.Ordinal))
                    throw new ArgumentException("Only primitive internal HMI tags have a creation body; external PLC/UDT mappings require a separately qualified operation.");
                RejectFields(payload, "properties", "placement", "bindings", "connection", "plcTag");
            }
            else if (operation == "external_tag_create")
            {
                if (Text(target, "family") != "unified")
                    throw new ArgumentException("Only Unified documents symbolic PlcTag access on integrated connections; Classic external tags need a separately qualified preserving XML adapter.");
                HmiRecipeRules.RequireName(Text(payload, "name"), "name");
                if (!PrimitiveTypes.Contains(Text(payload, "dataType"), StringComparer.Ordinal))
                    throw new ArgumentException("External tag creation is limited to primitive scalar PLC declarations; arrays, strings and whole UDT/struct values are not mapped.");
                var connection = payload["connection"] as JObject ?? throw new ArgumentException("An exact HMI connection identity is required, never only a name.");
                RequireSameHmi(target, connection, "connection");
                if (Text(connection, "kind") != "hmiConnection") throw new ArgumentException("connection must identify an hmiConnection.");
                var plcTag = payload["plcTag"] as JObject ?? throw new ArgumentException("An exact PLC tag identity is required, never only a symbol name.");
                if (plcTag.Properties().Any(p => !new[] { "projectPath", "plcPath", "scopePath", "objectPath", "kind", "name", "namespace", "memberPath" }.Contains(p.Name, StringComparer.Ordinal)))
                    throw new ArgumentException("plcTag contains unsupported fields; caller-provided evidence cannot authorize a PLC binding.");
                string kind = Text(plcTag, "kind");
                if (kind == "block")
                {
                    // Same unquoted dotted spelling as a root tag; indexed or quoted components have no proven derivation.
                    var members = plcTag["memberPath"] as JArray ?? throw new ArgumentException("A global DB identity requires the exact memberPath of one scalar member.");
                    if (members.Count < 1 || members.Count > 32 || members.Any(m => m.Type != JTokenType.String || !UnquotedComponent((string)m)))
                        throw new ArgumentException("memberPath must list 1 to 32 unquoted member names; array elements, quoted names and indexed paths are not mapped.");
                }
                else if (kind != "tag" || plcTag["memberPath"] != null) throw new ArgumentException("plcTag must identify a root PLC tag-table tag, or a global DB with an exact memberPath.");
                string plcPath = Text(plcTag, "plcPath", 4096);
                Text(plcTag, "objectPath", 4096);
                if (plcTag["scopePath"] != null && Text(plcTag, "scopePath", 4096) != plcPath)
                    throw new ArgumentException("Only root PLC tag tables and root global DBs have a documented symbolic HMI spelling; software-unit declarations are not mapped.");
                RejectFields(payload, "properties", "placement", "bindings");
            }
            else if (operation == "connection_create")
            {
                if (Text(target, "family") != "unified") throw new ArgumentException("connection_create uses the documented Unified HmiConnectionComposition.Create; Classic connections use classic_xml_import.");
                HmiRecipeRules.RequireName(Text(payload, "name"), "name");
                RejectFields(payload, "properties", "dataType", "placement", "bindings", "connection", "plcTag");
            }
            else if (operation == "object_create" || operation == "object_properties_set")
            {
                if (Text(target, "family") != "unified") throw new ArgumentException(operation + " uses documented Unified compositions; Classic objects use classic_xml_import.");
                string[] allowed;
                if (operation == "object_create")
                {
                    HmiRecipeRules.RequireName(Text(payload, "name"), "name");
                    string composition = Text(payload, "composition");
                    if (composition == "RuntimeSettings" || !FamilyProperties.TryGetValue(composition, out allowed))
                        throw new ArgumentException("composition must document Create(name): DiscreteAlarms, AnalogAlarms, DataLogs or AlarmLogs.");
                }
                else
                {
                    // The exact native family is checked against its own allowlist at prepare.
                    allowed = FamilyProperties.Values.SelectMany(v => v).ToArray();
                    if (payload["properties"] == null) throw new ArgumentException("properties is required.");
                    RejectFields(payload, "name");
                }
                var properties = payload["properties"];
                if (properties != null && (!(properties is JObject values) || values.Count < 1 || values.Count > 8)) throw new ArgumentException("properties must be an object with 1 to 8 allowlisted entries.");
                foreach (var p in (properties as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                {
                    if (!allowed.Contains(p.Name, StringComparer.Ordinal)) throw new ArgumentException("Property is outside the family-specific allowlist: " + p.Name);
                    if (IntegerProperties.TryGetValue(p.Name, out long max))
                    { if (p.Value.Type != JTokenType.Integer || !(((JValue)p.Value).Value is long value) || value < 0 || value > max) throw new ArgumentException(p.Name + " must be an integer from 0 through " + max + "."); }
                    else Text((JObject)p.Parent, p.Name);
                }
                RejectFields(payload, "dataType", "placement", "bindings", "connection", "plcTag");
            }
            else if (operation == "screen_create")
            {
                HmiRecipeRules.RequireName(Text(payload, "name"), "name");
                // The size must equal an existing screen's size of the same HMI; that native set is the allowlist.
                var size = payload["properties"] as JObject;
                if (size == null || size.Count != 2 || SizeFields.Any(k => size[k]?.Type != JTokenType.Integer || (long)size[k] < 1 || (long)size[k] > uint.MaxValue))
                    throw new ArgumentException("screen_create requires properties with exactly Width and Height (positive integers) copied from an existing screen of the same HMI.");
                RejectFields(payload, "dataType", "placement", "bindings", "connection", "plcTag");
            }
            else if (operation == "event_handler_set")
            {
                string eventType = Text(payload, "eventType", 64);
                if (eventType == "None" || !UnquotedComponent(eventType)) throw new ArgumentException("eventType must name one documented native event type, such as Tapped or Loaded.");
                // Untrusted script text: bounded and stored with CRLF line ends, never executed, evaluated or syntax-checked.
                if (payload["script"]?.Type != JTokenType.String) throw new ArgumentException("script must be an explicit string.");
                string script = (string)payload["script"];
                if (script.Trim().Length == 0 || NativeScriptText(script).Length > MaxScriptLength || script.Any(c => char.IsControl(c) && c != '\t' && c != '\r' && c != '\n'))
                    throw new ArgumentException("script must be 1 to " + MaxScriptLength + " characters (CRLF line ends) without control characters other than tab, CR and LF.");
                if (script.Replace("\r\n", "").IndexOf('\r') >= 0) throw new ArgumentException("script may contain CR only as part of a CRLF line end.");
                RejectFields(payload, "name", "properties", "dataType", "placement", "bindings", "connection", "plcTag");
            }
            else if (operation == "scalar_property_set" || operation == "item_properties_set")
            {
                var properties = payload["properties"] as JObject ?? throw new ArgumentException("properties is required.");
                if (properties.Count < 1 || properties.Count > (operation == "scalar_property_set" ? 1 : 3)) throw new ArgumentException("The operation's property count is outside its allowlist.");
                foreach (var p in properties.Properties())
                {
                    if (target.Value<string>("family") == "classic")
                    {
                        if (operation != "scalar_property_set" || p.Name != "BackColor" || p.Value.Type != JTokenType.String)
                            throw new ArgumentException("Classic permits only a screen BackColor scalar candidate with preserving native XML readback.");
                        HmiPreservationRules.ClassicColor((string)p.Value);
                    }
                    else if (p.Name == "Enabled" || p.Name == "Visible")
                    { if (p.Value.Type != JTokenType.Boolean) throw new ArgumentException(p.Name + " must be a Boolean."); }
                    else if (p.Name == "TabIndex")
                    { if (p.Value.Type != JTokenType.Integer || (long)p.Value < 0 || (long)p.Value > uint.MaxValue) throw new ArgumentException("TabIndex must be a bounded nonnegative integer."); }
                    else throw new ArgumentException("Property is outside the family-specific allowlist: " + p.Name);
                }
                RejectFields(payload, "name", "dataType", "placement", "bindings", "connection", "plcTag");
            }
            else if (operation == "classic_xml_import")
            {
                if (Text(target, "family") != "classic") throw new ArgumentException("classic_xml_import is the Classic preserving XML route; Unified has no documented screen export to verify it.");
                if (payload["xml"]?.Type != JTokenType.String) throw new ArgumentException("xml must be the complete supplied or edited native export document.");
                try { HmiPreservationRules.ClassicImportRoot(HmiPreservationRules.ReadXml((string)payload["xml"])); }
                catch (System.Xml.XmlException error) { throw new ArgumentException("xml is not a well-formed native export: " + error.Message); }
                RejectFields(payload, "properties", "name", "dataType", "placement", "bindings", "connection", "plcTag");
            }
            else if (operation == "classic_tag_table_create")
            {
                if (Text(target, "family") != "classic") throw new ArgumentException("classic_tag_table_create imports a Classic tag-table export document; Unified tags use tag_create or external_tag_create.");
                if (payload["xml"]?.Type != JTokenType.String) throw new ArgumentException("xml must be the complete native export document of the new tag table, for example a renamed copy of an existing table's export.");
                try { ClassicTagTableCreateRules.Describe(HmiPreservationRules.ReadXml((string)payload["xml"])); }
                catch (System.Xml.XmlException error) { throw new ArgumentException("xml is not a well-formed native export: " + error.Message); }
                RejectFields(payload, "properties", "name", "dataType", "placement", "bindings", "connection", "plcTag");
            }
            else if (operation == "classic_tag_add")
            {
                if (Text(target, "family") != "classic") throw new ArgumentException("classic_tag_add adds a tag to a Classic tag table; Unified tags use tag_create or external_tag_create.");
                string name = Text(payload, "name", ClassicTagAddRules.MaxNameLength);
                if (name != name.Trim() || name.Any(char.IsControl)) throw new ArgumentException("name must be the new tag's exact name without surrounding spaces.");
                if (payload["plcTag"]?.Type != JTokenType.String) throw new ArgumentException("plcTag must be the data block member path as hmi_classic_tag_tables reports it, for example DB_Name.Member.");
                ClassicTagAddRules.ParsePlcTag((string)payload["plcTag"]);
                if (payload["connection"]?.Type != JTokenType.String) throw new ArgumentException("connection must be the exact name of the HMI connection to the PLC.");
                Text(payload, "connection", 256);
                Text(payload, "acquisitionCycle", 256);
                RejectFields(payload, "properties", "dataType", "placement", "bindings");
            }
            else if (operation == "item_place" || operation == "item_create")
            {
                var placement = payload["placement"] as JObject ?? throw new ArgumentException("An explicit placement rectangle is required.");
                if (placement.Count != 4) throw new ArgumentException("Placement requires exactly left, top, width and height.");
                foreach (string key in new[] { "left", "top", "width", "height" })
                    if (placement[key]?.Type != JTokenType.Integer) throw new ArgumentException("Placement requires integer " + key + ".");
                if (operation == "item_create")
                {
                    HmiRecipeRules.RequireName(Text(payload, "name"), "name");
                    if (!ItemTypes.Contains(Text(payload, "itemType"), StringComparer.Ordinal)) throw new ArgumentException("itemType must be one of: " + string.Join(", ", ItemTypes) + ".");
                }
                else RejectFields(payload, "name");
                RejectFields(payload, "dataType", "properties", "bindings", "connection", "plcTag");
            }
            else
            {
                var bindings = payload["bindings"] as JArray ?? throw new ArgumentException("An explicit binding array is required.");
                if (bindings.Count < 1 || bindings.Count > (operation == "dynamization_set" ? 1 : 200)) throw new ArgumentException("At most 200 explicit bindings, or one tag dynamization, are accepted.");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var token in bindings)
                {
                    var binding = token as JObject ?? throw new ArgumentException("A binding must be an object.");
                    if (binding.Properties().Any(p => !new[] { "property", "tagIdentity", "expectedValue", "dataType" }.Contains(p.Name, StringComparer.Ordinal)))
                        throw new ArgumentException("A binding contains unsupported fields; caller-provided evidence cannot authorize rewiring.");
                    if (!seen.Add(Text(binding, "property"))) throw new ArgumentException("Duplicate binding property.");
                    Text(binding, "dataType");
                    var tag = binding["tagIdentity"] as JObject ?? throw new ArgumentException("Binding requires an exact HMI tag identity, never only a name.");
                    RequireSameHmi(target, tag, "binding");
                    if (operation == "existing_binding_set" && binding["expectedValue"] == null) throw new ArgumentException("Changing an existing binding requires its observed expectedValue.");
                    if (operation == "dynamization_set")
                    {
                        // Create-only: an existing dynamization is never replaced, so no expectedValue applies.
                        string property = Text(binding, "property");
                        if (!DynamizedProperties.Contains(property, StringComparer.Ordinal) || binding["expectedValue"] != null)
                            throw new ArgumentException("dynamization_set creates one tag dynamization of ProcessValue, Visible or Enabled; script dynamizations and replacing existing ones are not offered.");
                        if (property != "ProcessValue" && Text(binding, "dataType") != "Bool") throw new ArgumentException(property + " can only be dynamized by a Bool tag.");
                    }
                }
                RejectFields(payload, "name", "dataType", "properties", "placement", "connection", "plcTag");
            }
        }

        internal static JObject Gate(string family, string profile, string operation)
        {
            HmiRecipeRules.RequireFamily(family);
            if (!Operations.Contains(operation, StringComparer.Ordinal)) throw new ArgumentException("Unknown HMI operation.");
            bool classicScalar = family == "classic" && operation == "scalar_property_set";
            bool classicCreate = operation == "classic_tag_table_create" || operation == "classic_tag_add";
            bool classicXml = operation == "classic_xml_import", body = family == "unified" ? !classicXml && !classicCreate : classicScalar || classicXml || classicCreate;
            string reason = operation == "classic_tag_add"
                ? family == "classic"
                    ? "Adds one PLC-backed tag to an existing Classic tag table through the classic_xml_import route of that table (Import(Override), exact readback). The worker builds the document: the table's export plus a clone of a captured tag of the same PLC data type and member names, with the requested name, PLC tag, connection and acquisition cycle; it never takes Length or members from the caller. A taken tag name, a missing connection or cycle, or a PLC member that is not accessible from HMI refuses before any import."
                    : "Classic tags are added to Classic tag tables; Unified tags use tag_create or external_tag_create."
                : classicCreate
                ? family == "classic"
                    ? "TagTableComposition.Import(FileInfo, ImportOptions) is documented; V21 has no TagTableComposition.Create(name). The body imports one complete tag-table export document with ImportOptions.None into the folder of an existing table, after refusing a table or tag name the HMI already uses, and requires the new table's native re-export to equal the document. Unrelated-content preservation, compile, save/reopen and archive-recovery gates apply as for classic_xml_import."
                    : "Classic tag tables are created from export documents; Unified tags use tag_create or external_tag_create."
                : classicXml
                ? family == "classic"
                    ? "Classic per-object export and owning-composition Import(Override) are documented. Exact supplied-document readback, whole-HMI unrelated-content preservation, import dependency closure, compile, save/reopen and recovered-project equality have not passed for this exact device/runtime profile."
                    : "Document import is the Classic route; installed V21 Unified exposes no screen export to verify a preserving import."
                : family == "unified" && operation == "external_tag_create"
                ? "The Unified external-tag body proves the integrated connection's PLC owner through native CommunicationManagement endpoints and the exact root PLC tag/type before writing. Tag-table export dependency closure, unrelated-resource preservation, compiler, save/reopen, archive-recovery and PLC communication gates have not passed for this exact device/runtime profile."
                : family != "unified" && (operation == "connection_create" || operation == "object_create" || operation == "object_properties_set" || ScreenOperations.Contains(operation))
                ? "Unified-only operation: the inspected Classic V21 surface has no typed connection, alarm, log, runtime-settings, screen, screen-item, dynamization or event-handler creation/setter route; Classic objects use the preserving classic_xml_import."
                : ScreenOperations.Contains(operation)
                ? "HmiScreenComposition.Create(name), HmiScreenItemBaseComposition.Create<T>(name), DynamizationBaseComposition.Create<TagDynamization>(propertyName) and the object's EventHandlers Create(eventType) are documented. Bodies create one new screen (size copied from an existing screen), allowlisted item (rectangle within the screen), tag dynamization or event handler (script stored with CRLF line ends, never executed) with exact typed readback, and may add only that object's own typed-readback subtree. Created-subtree readback, unrelated-content preservation, compile, save/reopen, archive-recovery and visual gates have not passed for this exact device/runtime profile."
                : operation == "connection_create"
                ? "HmiConnectionComposition.Create(name) is documented, but Partner/Station/Node are read-only. The body creates only the software connection of one valid native CommunicationManagement endpoint pair of that name with exactly one partner PLC, then verifies the derived Partner and a driver. That derivation, unrelated-content preservation, compile, save/reopen and archive-recovery gates have not passed for this exact device/runtime profile."
                : operation == "object_create" || operation == "object_properties_set"
                ? "Discrete/analog alarm and data/alarm log compositions document Create(name); alarms, logs and runtime settings document the allowlisted typed setters, with name references resolved natively and precise typed readback. Created-subtree readback, unrelated-content preservation, compile, save/reopen and archive-recovery gates have not passed for this exact device/runtime profile."
                : family == "unified" && operation == "tag_create"
                ? "Unified tag export is documented, but the native export/readback dependency closure and unrelated-resource preservation, compiler, save/reopen and archive-recovery gates have not passed for this exact device/runtime profile."
                : family == "unified"
                    ? "Installed V21 Unified APIs expose typed properties/placement/bindings, but no screen Export method was found; a complete readback of events, dynamics, translations, resources and unknown payloads has not been established."
                    : classicScalar
                        ? "Classic screen export is documented. Exact BackColor property readback, full export/dependency coverage, unrelated-content preservation, compile, save/reopen and recovered-project equality have not passed for this exact device/runtime profile."
                        : "Classic has no typed screen-item or primitive tag Create route in the inspected V21 assembly; a family-specific preserving XML creation/binding adapter and its dependency closure remain required.";
            var carrier = Kinds.FirstOrDefault(k => k.Value.Family == family && k.Value.Operations.Contains(operation, StringComparer.Ordinal));
            var carrierProfiles = carrier.Key == null ? null : ProductionProfiles(carrier.Key, operation, carrier.Value.Profiles);
            if (carrier.Key != null) reason += " Change kind " + carrier.Key + " admits this operation only on " + (carrierProfiles.Length == 0 ? "a qualification Host (no production profile yet)" : string.Join(" or ", carrierProfiles))
                + (operation == "classic_xml_import" ? " and only for a screen or tag table" : operation == "classic_tag_table_create" ? " and only with an existing tag table as target (the new table is created beside it)" : operation == "classic_tag_add" ? " and only with an existing tag table as target" : "") + ", under its own qualification gate; hmi_engineering never does.";
            return new JObject { ["family"] = family, ["targetProfile"] = profile ?? "unknown", ["operation"] = operation,
                ["apiAvailability"] = body ? "available" : family == "unified" ? "unavailable" : "partial",
                ["bridgeImplementation"] = body ? "guarded_body" : "unavailable",
                ["nativeQualification"] = "unverified", ["available"] = false, ["reasonCode"] = "HmiPreservationUnavailable", ["reason"] = reason,
                ["requiredGates"] = RequiredGates(operation),
                ["engineeringVerified"] = false, ["preservationVerified"] = false, ["persistenceVerified"] = false, ["recoveryVerified"] = false, ["runtimeVerified"] = false };
        }

        /// <summary>The gate of an admitted kind: the operation's hmi_engineering gate, opened only within the kind's family, operations
        /// and (classic_xml_import) native types, on a production profile or on qualificationProfile, which the worker passes only for
        /// a project it retrieved or created itself.</summary>
        internal static JObject KindGate(string kind, string family, string profile, string operation, string nativeType, string qualificationProfile = null)
        {
            if (!Kinds.TryGetValue(kind ?? "", out var admitted)) throw new ArgumentException("Unknown HMI change kind.");
            var gate = Gate(family, profile, operation);
            bool scope = family == admitted.Family && admitted.Operations.Contains(operation, StringComparer.Ordinal)
                && (operation != "classic_xml_import" || (kind == "hmi_classic_screen_edit" ? ClassicScreenEditTypes : ClassicImportTypes).Contains(nativeType, StringComparer.Ordinal))
                && (operation != "classic_tag_table_create" && operation != "classic_tag_add" || nativeType == ClassicTagTableType)
                && (kind != "hmi_classic_screen_edit" || ClassicScreenEditTypes.Contains(nativeType, StringComparer.Ordinal));
            var productionProfiles = ProductionProfiles(kind, operation, admitted.Profiles);
            bool production = scope && productionProfiles.Contains(profile, StringComparer.Ordinal);
            bool qualification = !production && scope && profile != null && profile == qualificationProfile && admitted.QualificationProfiles.Contains(profile, StringComparer.Ordinal);
            bool available = production || qualification;
            gate["available"] = available;
            gate["admission"] = production ? "production" : qualification ? "qualification" : null;
            gate["nativeQualification"] = production ? "verified" : "unverified";
            gate["reasonCode"] = available ? null : "HmiPreservationUnavailable";
            gate["reason"] = production ? "Opened for change kind " + kind + " on a natively qualified profile (1 November 2026); every other HMI write stays behind the closed preservation gate."
                : qualification ? "Qualification-only admission of profile " + profile + " for change kind " + kind + " in a project this worker retrieved; production admits " + Admitted(productionProfiles) + "."
                : !scope ? "Change kind " + kind + " admits only " + string.Join(" and ", admitted.Operations) + " on " + admitted.Family + " HMIs"
                    + (admitted.Operations.Contains("classic_xml_import") ? " (classic_xml_import of a screen or tag table only" + (admitted.Operations.Contains("classic_tag_table_create") ? ", classic_tag_table_create with an existing tag table as target, classic_tag_add to an existing tag table" : "") + ")" : "") + "; this request stays behind the closed preservation gate."
                : productionProfiles.Length == 0 ? "Change kind " + kind + " has passed native qualification on no profile yet (this target's profile is " + (profile ?? "unknown") + "); it stays behind the closed preservation gate outside a qualification Host."
                : (operation == "classic_tag_table_create" || operation == "classic_tag_add" ? operation + " of change kind " : "Change kind ") + kind + " passed native qualification on " + string.Join(" and ", productionProfiles) + " only (this target's profile is " + (profile ?? "unknown") + "); other profiles stay behind the closed preservation gate.";
            if (kind == "hmi_classic_screen_edit")
            {
                gate["nativeQualification"] = "unverified";
                gate["preservationScope"] = HmiPreservationRules.ClassicScreenPolicy;
                gate["reason"] = available
                    ? "Bounded Classic RT Advanced screen editing. Every regular screen, screen template and pop-up screen of the selected HMI is compared; shared resources and other HMIs are not compared. Native test evidence is separate from profile-wide qualification."
                    : "hmi_classic_screen_edit admits only classic_xml_import of an existing regular screen, screen template or pop-up screen on classic-rt-advanced.";
            }
            return gate;
        }

        /// <summary>An admitted kind fixes the family and operations of the hmi_engineering payload; hmi_engineering itself takes every operation.</summary>
        internal static void RequireKind(string kind, JObject payload)
        {
            if (payload?["additionalScreens"] != null && kind != "hmi_classic_screen_edit")
                throw new ArgumentException("additionalScreens is limited to the bounded Classic screen edit kind.");
            if (kind == "hmi_classic_screen_edit") ClassicScreenBatchRules.Members(payload);
            if (!Kinds.TryGetValue(kind ?? "", out var admitted)) return;
            if (payload?["target"]?.Value<string>("family") != admitted.Family || !admitted.Operations.Contains(payload.Value<string>("operation"), StringComparer.Ordinal))
                throw new ArgumentException(kind + " takes the hmi_engineering payload of " + string.Join(" or ", admitted.Operations) + " on a " + admitted.Family + " HMI.");
        }

        private static string Admitted(string[] profiles) => profiles.Length == 0 ? "no profile yet" : string.Join(" or ", profiles);

        internal static bool IsAdmittedKind(string kind) => kind != null && Kinds.ContainsKey(kind);

        // The kinds hmi_content_fingerprint captures for: every HMI change kind, and the Classic screen edit with its lease.
        internal static bool IsFingerprintKind(string kind) =>
            kind == "hmi_engineering" || kind == "hmi_text_list_import" || kind == "hmi_classic_screen_edit" || IsAdmittedKind(kind);

        /// <summary>The coverage notes a kind accepts in place of a complete capture; null when it requires a complete one (hmi_engineering).</summary>
        internal static string[] StandingNotes(string kind)
            => kind == "hmi_classic_screen_edit" ? new[] { HmiPreservationRules.ClassicScreenExportNote }
            : KindFamily(kind) == "classic" ? new[] { HmiPreservationRules.ClassicExportNote }
            : KindFamily(kind) == "unified" ? new[] { HmiPreservationRules.UnifiedTagTableExportNote, HmiPreservationRules.UnifiedTypedReadbackNote }
            : null;

        // The family of an admitted kind or of hmi_text_list_import (Unified); null for hmi_engineering and unknown kinds.
        private static string KindFamily(string kind)
            => kind == "hmi_text_list_import" ? "unified" : kind != null && Kinds.TryGetValue(kind, out var admitted) ? admitted.Family : null;

        /// <summary>Whether the capture shows only the kind's standing notes, every HMI of the kind's family (StandingNotesOnly).</summary>
        internal static bool ScopeAccepted(string kind, JObject manifest)
        {
            if (!(StandingNotes(kind) is string[] notes)) return false;
            if (kind == "hmi_classic_screen_edit") return StandingNotesOnly(manifest, KindFamily(kind), notes) && ClassicScreenScopeOnly(manifest);
            if (kind == "hmi_classic_import" && manifest?.Value<string>("scopePolicy") == HmiPreservationRules.ClassicTagTablePolicy)
                return ClassicTagTableScopeOnly(manifest);
            if (kind == "hmi_classic_import" && manifest?.Value<string>("scopePolicy") == HmiPreservationRules.ClassicTagTablesOnlyPolicy)
                return ClassicTagTablesOnly(manifest);
            return StandingNotesOnly(manifest, KindFamily(kind), notes) && manifest?["scopePolicy"] == null;
        }

        /// <summary>Kinds whose apply accepts compiler findings that disappear (ClassicScreenCompileRules.NoNewProblems) rather than
        /// requiring exactly the baseline's: the Classic screen edit, and a Classic tag-table import, whose new tags resolve
        /// "tag does not exist" findings in screens that already reference them. Any new or worsened finding still fails.</summary>
        internal static bool AllowsResolvedCompileProblems(string kind, JObject beforeManifest)
            => kind == "hmi_classic_screen_edit"
                || kind == "hmi_classic_import" && (beforeManifest?.Value<string>("scopePolicy") == HmiPreservationRules.ClassicTagTablePolicy
                    || beforeManifest?.Value<string>("scopePolicy") == HmiPreservationRules.ClassicTagTablesOnlyPolicy);

        // The tag-table import scope: the full Classic capture without graphic lists. Every target must record the excluded
        // graphic-list note next to the standing note, and no graphic-list artifact may appear in it.
        private static bool ClassicTagTableScopeOnly(JObject manifest)
        {
            var missing = manifest["missingCoverage"] as JArray;
            var targets = manifest["targets"] as JArray;
            var artifacts = manifest["artifacts"] as JObject;
            if (!StandingNotesOnly(manifest, "classic", HmiPreservationRules.ClassicExportNote, HmiPreservationRules.ClassicGraphicListExcludedNote)
                || artifacts == null || artifacts.Count == 0) return false;
            int excluded = missing.Count(n => (string)n == HmiPreservationRules.ClassicGraphicListExcludedNote);
            int standing = missing.Count(n => (string)n == HmiPreservationRules.ClassicExportNote);
            return excluded == targets.Count && standing == targets.Count
                && artifacts.Properties().All(p => p.Name.IndexOf("/graphicLists/", StringComparison.Ordinal) < 0);
        }

        // The reuse scope of a tag-table import: one Classic HMI, only its tag tables, and exactly the tag-tables-only note.
        private static bool ClassicTagTablesOnly(JObject manifest)
        {
            string hmiPath = manifest.Value<string>("hmiPath");
            var artifacts = manifest["artifacts"] as JObject;
            var targets = manifest["targets"] as JArray;
            var missing = manifest["missingCoverage"] as JArray;
            return manifest.Value<string>("family") == "classic" && !string.IsNullOrWhiteSpace(hmiPath) && targets?.Count == 1
                && targets[0].Value<string>("hmiPath") == hmiPath
                && missing?.Count == 1 && (string)missing[0] == HmiPreservationRules.ClassicTagTablesOnlyNote
                && artifacts != null && artifacts.Count > 0
                && artifacts.Properties().All(p => p.Name.StartsWith(hmiPath + "/tagTables/", StringComparison.Ordinal));
        }

        private static bool ClassicScreenScopeOnly(JObject manifest)
        {
            string hmiPath = manifest.Value<string>("hmiPath");
            var artifacts = manifest["artifacts"] as JObject;
            var targets = manifest["targets"] as JArray;
            return manifest.Value<string>("scopePolicy") == HmiPreservationRules.ClassicScreenPolicy
                && !string.IsNullOrWhiteSpace(hmiPath) && targets?.Count == 1
                && targets[0].Value<string>("hmiPath") == hmiPath
                && (manifest["missingCoverage"] as JArray)?.Count == 1
                && artifacts != null && artifacts.Count > 0
                && artifacts.Properties().All(p => HmiPreservationRules.ClassicScreenEditSegments.Any(s => p.Name.StartsWith(hmiPath + s, StringComparison.Ordinal)));
        }

        internal static string ClassicScreenFingerprint(string projectPath, string lastModified, bool isModified, string contentHash, bool locationIndependent)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || string.IsNullOrWhiteSpace(lastModified)
                || contentHash == null || contentHash.Length != 64 || contentHash.Any(c => !Uri.IsHexDigit(c)))
                throw new ArgumentException("A screen fingerprint requires project state and a complete declared-scope SHA-256.");
            var snapshot = new JObject { ["policy"] = HmiPreservationRules.ClassicScreenPolicy, ["contentHash"] = contentHash };
            if (!locationIndependent)
            {
                snapshot["projectPath"] = projectPath;
                snapshot["lastModified"] = lastModified;
                snapshot["isModified"] = isModified;
            }
            return HmiPreservationRules.Hash(snapshot.ToString(Newtonsoft.Json.Formatting.None));
        }

        /// <summary>A capture whose only gaps are the given standing notes of one family: no native capture failure, every target of
        /// that family, every note one of them (no typed read error, no other note) and a valid observed-artifacts hash, which then
        /// serves as its content hash. (Here, not in HmiPreservationRules: TiaMcp.Core links that file without Newtonsoft.Json.)</summary>
        internal static bool StandingNotesOnly(JObject manifest, string family, params string[] notes)
        {
            if (manifest == null || manifest["nativeFailure"]?.Type is JTokenType type && type != JTokenType.Null || manifest.Value<string>("family") != family) return false;
            var missing = manifest["missingCoverage"] as JArray; var targets = manifest["targets"] as JArray;
            string observed = manifest.Value<string>("observedArtifactsHash");
            return missing != null && targets != null && targets.Count > 0 && targets.All(t => t.Value<string>("family") == family)
                && missing.All(n => n.Type == JTokenType.String && notes.Contains((string)n, StringComparer.Ordinal))
                && observed != null && observed.Length == 64 && observed.All(Uri.IsHexDigit);
        }

        internal static JArray RequiredGates(string operation)
        {
            if (!Operations.Contains(operation, StringComparer.Ordinal)) throw new ArgumentException("Unknown HMI operation.");
            var gates = new JArray("exactProfileFixture", "cleanBaselineCompile", "completePreservationScope", "dependencyClosure",
                "preciseReadback", "unrelatedContentPreserved", "nativeCompile", "saveReopen", "archiveRecoveryEquality",
                "staleTargetRejected", "staleDependencyRejected", "idempotentApply", "interruptedWriteRecovery", "visualInspection");
            switch (operation)
            {
                case "scalar_property_set": gates.Add("exactScalarPropertyDelta"); break;
                case "item_properties_set": gates.Add("exactItemPropertyDelta"); break;
                case "tag_create": gates.Add("newTagNamespaceUnique"); gates.Add("internalTagIsolation"); break;
                case "item_place": gates.Add("exactRectangleWithinScreen"); gates.Add("faceplateTypeIdentityPreserved"); break;
                case "existing_binding_set": gates.Add("existingBindingGuard"); gates.Add("exactTypedBindingOwnership"); break;
                case "explicit_binding_set": gates.Add("exactTypedBindingOwnership"); gates.Add("bindingDependencyClosure"); break;
                case "external_tag_create": gates.Add("newTagNamespaceUnique"); gates.Add("exactConnectionOwnership"); gates.Add("exactPlcDeclarationType"); break;
                case "classic_xml_import": gates.Add("exactDocumentDelta"); gates.Add("objectIdentityPreserved"); break;
                case "classic_tag_table_create": gates.Add("exactDocumentDelta"); gates.Add("newTableNamespaceUnique"); gates.Add("newTagNamespaceUnique"); break;
                case "classic_tag_add": gates.Add("exactDocumentDelta"); gates.Add("newTagNamespaceUnique"); gates.Add("plcMemberHmiAccessible"); gates.Add("referenceTagMatchesPlcType"); break;
                case "connection_create": gates.Add("newConnectionNamespaceUnique"); gates.Add("exactConnectionOwnership"); break;
                case "object_create": gates.Add("newObjectNamespaceUnique"); gates.Add("exactObjectPropertyDelta"); gates.Add("referenceDependencyClosure"); break;
                case "object_properties_set": gates.Add("exactObjectPropertyDelta"); gates.Add("referenceDependencyClosure"); break;
                case "screen_create": gates.Add("newScreenNamespaceUnique"); gates.Add("exactScreenSizeReadback"); break;
                case "item_create": gates.Add("newItemNamespaceUnique"); gates.Add("exactRectangleWithinScreen"); break;
                case "dynamization_set": gates.Add("newDynamizationOnly"); gates.Add("exactTypedBindingOwnership"); gates.Add("bindingDependencyClosure"); break;
                case "event_handler_set": gates.Add("newEventHandlerOnly"); gates.Add("exactScriptTextReadback"); gates.Add("scriptNeverExecuted"); break;
            }
            return gates;
        }

        /// <summary>The script text V21 stores: every line ends with CRLF (run hn1, 2 November 2026: ScriptCode read back an LF
        /// script with CRLF). The bridge writes this form, so the exact readback compares like with like.</summary>
        internal static string NativeScriptText(string script) => script.Replace("\r\n", "\n").Replace("\n", "\r\n");

        internal static string Text(JObject value, string key, int max = 256)
        {
            if (value?[key]?.Type != JTokenType.String) throw new ArgumentException(key + " must be an explicit string.");
            string result = (string)value[key];
            if (string.IsNullOrWhiteSpace(result) || result.Length > max || result.Any(char.IsControl)) throw new ArgumentException("Invalid " + key + ".");
            return result;
        }
        private static void RequireSameHmi(JObject target, JObject other, string role)
        {
            if (Text(other, "family") != Text(target, "family")) throw new ArgumentException("The " + role + " belongs to a different HMI family.");
            foreach (string key in new[] { "projectCopyId", "sessionGeneration", "hmiPath", "objectPath" })
                if (key == "objectPath") Text(other, key, 4096);
                else if (Text(other, key, 4096) != Text(target, key, 4096)) throw new ArgumentException("A " + role + " must belong to the exact same HMI/project/session.");
        }
        private static bool UnquotedComponent(string name)
            => name.Length > 0 && name.Length <= 128 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_');
        private static void RejectFields(JObject payload, params string[] fields)
        { foreach (string field in fields) if (payload[field] != null) throw new ArgumentException(field + " is not applicable to this operation."); }
    }
}
