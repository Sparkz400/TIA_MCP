#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // F-block edits through the ordinary block kinds (docs/guides/engineering-workflows.md#editing-the-safety-program). A payload
    // asks for the safety route with safetyAcknowledged=true; the worker takes it exactly when the target is a user F-block, and
    // the Host admits it only with --enable-safety-changes. Nothing here accepts, validates or signs a safety program, writes a
    // safety setting or touches a safety password: the person reviews the change in TIA and accepts it there. Free of Siemens
    // types, so the decisions are tested offline (tests/TiaMcp.HardwareEngineering.Tests/SafetyEditChecks.cs).
    internal static class SafetyEditRules
    {
        /// <summary>The statement every safety change carries in its preview, result and review artifact.</summary>
        internal const string AcceptanceStatement = "This change edits the safety program offline only. The tool does not validate, accept, approve or sign the safety program, " +
            "does not change safety settings or the safety password, and downloads nothing. Compare the collective and software offline signatures before and after, " +
            "review every changed F-block in TIA Portal, and accept the change there yourself: repeat your acceptance procedure (safety printout, signature record and the " +
            "function tests your safety plan requires) before the program runs on a machine.";

        /// <summary>The ordinary block kinds that take an F-block target with safetyAcknowledged=true.</summary>
        internal static readonly string[] Kinds =
            { "graphical_operand_set", "graphical_network_patch", "graphical_network_insert", "call_parameter_set", "block_import_xml", "block_delete" };

        /// <summary>The payload field and credential slot of the safety program password reference, and its credential purpose.</summary>
        internal const string CredentialSlot = "safetyCredential";
        internal const string CredentialPurpose = "safetyProgram";

        internal static bool IsSafetyLanguage(string language) => language != null && language.StartsWith("F_", StringComparison.Ordinal);

        /// <summary>User F-blocks: F-LAD, F-FBD and F-DB. F-STL, F-CALL and the library languages are generated or system content.</summary>
        internal static bool IsUserLanguage(string language) => language == "F_LAD" || language == "F_FBD" || language == "F_DB";

        internal static bool IsGraphicalKind(string kind) => kind != "block_import_xml" && kind != "block_delete" && Kinds.Contains(kind, StringComparer.Ordinal);

        /// <summary>True when the payload asks for the F-block route. Refuses a flag other than true, a kind that does not take it and
        /// any batch: F-blocks are changed one change at a time, so every change has its own signatures and review.</summary>
        internal static bool Requested(string kind, JObject payload, bool batchItem)
        {
            if (payload?["safetyAcknowledged"] == null) return false;
            if (!Kinds.Contains(kind, StringComparer.Ordinal))
                throw new BridgeException("InvalidRequest", kind + " does not take safetyAcknowledged. F-blocks are edited with " + string.Join(", ", Kinds) + " or safety_import_xml.");
            if (payload["safetyAcknowledged"].Type != JTokenType.Boolean || !payload.Value<bool>("safetyAcknowledged"))
                throw new BridgeException("InvalidRequest", "safetyAcknowledged must be true, or be omitted for a standard block.");
            if (payload["items"] != null || batchItem)
                throw new BridgeException("InvalidRequest", "safetyAcknowledged cannot accompany items: a batch never changes an F-block. Prepare each F-block change on its own, so each has its own signatures and review.");
            return true;
        }

        /// <summary>The F-block route is taken exactly when the target is an F-block, and only for user F-blocks.</summary>
        internal static void RequireRoute(string kind, string blockName, string language, bool requested)
        {
            bool safety = IsSafetyLanguage(language);
            if (safety && !requested)
                throw new BridgeException("SafetyBoundary", blockName + " is an F-block (" + language + "); changing it changes the safety program. Add safetyAcknowledged: true to the payload " +
                    "(the Host must run with --enable-safety-changes). The change then shows the safety signatures before and after, and you accept it in TIA yourself. Nothing was prepared.");
            if (!safety && requested)
                throw new BridgeException("InvalidRequest", "safetyAcknowledged=true selects an F-block, and " + blockName + " is a standard block (" + (language ?? "unknown language") + "). Omit safetyAcknowledged.");
            if (!safety) return;
            if (!IsUserLanguage(language))
                throw new BridgeException("UnsupportedSafetyBlock", blockName + " is " + language + ": only user F-LAD, F-FBD and F-DB blocks are changed; F-system, generated and library blocks are excluded.");
            if (IsGraphicalKind(kind) && language == "F_DB")
                throw new BridgeException("UnsupportedLanguage", kind + " edits F-LAD/F-FBD networks; " + blockName + " is an F-DB. Change an F-DB with block_import_xml and safetyAcknowledged.");
        }

        /// <summary>Whether a block XML import takes the safety route: every top-level block is an F-block or none is. safety_import_xml always does.</summary>
        internal static bool ImportRoute(string kind, bool requested, IReadOnlyCollection<bool> blockIsSafety)
        {
            bool safety = kind == "safety_import_xml" || requested;
            if (blockIsSafety.Any(isSafety => isSafety != safety))
                throw new BridgeException(requested && blockIsSafety.All(isSafety => !isSafety) ? "InvalidRequest" : "SafetyBoundary",
                    requested && blockIsSafety.All(isSafety => !isSafety) ? "safetyAcknowledged=true selects F-blocks, and the XML holds standard blocks only. Omit safetyAcknowledged."
                    : safety ? "The safety route imports F-blocks only; standard blocks go in a separate block_import_xml without safetyAcknowledged. Nothing was prepared."
                    : "The XML holds F-blocks. Import them with safetyAcknowledged: true (or safety_import_xml) in a change of their own; standard and F-blocks are never mixed. Nothing was prepared.");
            return safety;
        }

        /// <summary>One block of a runtime group by role, as SafetyAdministration names them.</summary>
        internal static IEnumerable<(string Role, string Name)> RuntimeGroupBlocks(JObject group)
        {
            foreach (var role in new[] { "mainSafetyBlockName", "mainSafetyBlockInstanceDbName", "fObName", "infoDbName", "preProcessingName", "postProcessingName" })
                if (group?[role]?.Type == JTokenType.String && !string.IsNullOrWhiteSpace(group.Value<string>(role))) yield return (role, group.Value<string>(role));
        }

        // Usage of an F-block, from the cross-references of the F-blocks themselves (OpennessSession.SafetyEditing.cs).
        internal const string UsageRuntimeGroup = "runtimeGroup";
        internal const string UsageCalled = "calledFromSafetyProgram";
        internal const string UsageReferencedOnly = "referencedOutsideSafetyProgram";
        internal const string UsageUnreferenced = "notReferenced";
        internal const string UsageUnknown = "unknown";

        /// <summary>Classifies each F-block. roots are the runtime-group blocks (main safety block and its instance DB); edges are
        /// (user, used) block paths from any native reference, both directions of each block's own cross-references; an instance DB
        /// uses its FB. A block reached from a root is called from the safety program. A block whose own cross-references could not be
        /// read is unknown unless it is reached: no evidence is never read as "unused".</summary>
        internal static Dictionary<string, string> Usage(IEnumerable<string> blocks, IEnumerable<string> roots, IEnumerable<(string User, string Used)> edges, ICollection<string> unread)
        {
            var all = new HashSet<string>(blocks, StringComparer.Ordinal);
            var rootSet = new HashSet<string>(roots.Where(all.Contains), StringComparer.Ordinal);
            var outgoing = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var referenced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (user, used) in edges)
            {
                if (user == null || used == null || user == used) continue;
                if (!outgoing.TryGetValue(user, out var list)) outgoing[user] = list = new List<string>();
                list.Add(used);
                referenced.Add(used);
            }
            var reached = new HashSet<string>(rootSet, StringComparer.Ordinal);
            var queue = new Queue<string>(rootSet);
            while (queue.Count > 0)
                foreach (var next in outgoing.TryGetValue(queue.Dequeue(), out var list) ? list : new List<string>())
                    if (reached.Add(next)) queue.Enqueue(next);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var block in all)
                result[block] = rootSet.Contains(block) ? UsageRuntimeGroup : reached.Contains(block) ? UsageCalled
                    : unread != null && unread.Contains(block) ? UsageUnknown : referenced.Contains(block) ? UsageReferencedOnly : UsageUnreferenced;
            return result;
        }

        /// <summary>The user of block in one native reference, or null when the reference is not a use of block by something else.
        /// Each end is (the block that holds it, or null for a tag, HMI or other non-block object; its native key). With a stated
        /// direction the subject must lie in block and the actor outside it; without one either end in block counts, so a use is never
        /// missed. The user is its block path, or the key of a non-block object.</summary>
        internal static string UserOf(string block, (string Block, string Key)? actor, (string Block, string Key)? subject, (string Block, string Key) source, (string Block, string Key) target)
        {
            string Id((string Block, string Key) end) => end.Block ?? end.Key;
            if (actor != null && subject != null)
                return subject.Value.Block == block && actor.Value.Block != block ? Id(actor.Value) : null;
            if (source.Block == block && target.Block != block) return Id(target);
            if (target.Block == block && source.Block != block) return Id(source);
            return null;
        }

        /// <summary>Why an F-block cannot be deleted, or null. Only a user F-block that no runtime group names, that is not generated or
        /// protected, and whose own cross-references name no user is deleted.</summary>
        internal static string DeleteRefusal(string name, string language, bool knowHowProtected, bool generated, IEnumerable<string> runtimeGroupRoles, string usage)
        {
            if (!IsUserLanguage(language)) return name + " is " + (language ?? "an unknown language") + ": only user F-LAD, F-FBD and F-DB blocks are deleted.";
            if (generated) return name + " lies in a generated system block group; the F-system owns it.";
            if (knowHowProtected) return name + " is know-how protected.";
            var roles = runtimeGroupRoles?.ToArray() ?? Array.Empty<string>();
            if (roles.Length > 0) return name + " is named by an F-runtime group (" + string.Join(", ", roles) + "); change the runtime group in TIA instead.";
            switch (usage)
            {
                case UsageUnreferenced: return null;
                case UsageCalled: return name + " is called from the safety program.";
                case UsageReferencedOnly: return name + " is still referenced by another block (see usage evidence); delete or change that block first.";
                case UsageRuntimeGroup: return name + " belongs to an F-runtime group.";
                default: return name + "'s cross-references could not be read, so nothing proves it unused.";
            }
        }

        /// <summary>One block of a PLC before or after a call that generates blocks (safety_fio_status_block_generate).</summary>
        internal sealed class BlockRow
        {
            internal string Path, Name, Language, Modified;
            internal int Number;
        }

        /// <summary>The blocks a call created, removed or changed (another modification time, language or number), by path.</summary>
        internal static JObject BlockListChanges(IEnumerable<BlockRow> before, IEnumerable<BlockRow> after)
        {
            var old = before.GroupBy(row => row.Path, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var now = after.GroupBy(row => row.Path, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            JObject Row(BlockRow row) => new JObject { ["path"] = row.Path, ["name"] = row.Name, ["programmingLanguage"] = row.Language, ["number"] = row.Number };
            var changed = now.Values.Where(row => old.TryGetValue(row.Path, out var was) && (was.Modified != row.Modified || was.Language != row.Language || was.Number != row.Number))
                .OrderBy(row => row.Path, StringComparer.Ordinal).Select(row => { var item = Row(row); item["modifiedBefore"] = old[row.Path].Modified; item["modifiedAfter"] = row.Modified; return item; });
            return new JObject
            {
                ["created"] = new JArray(now.Values.Where(row => !old.ContainsKey(row.Path)).OrderBy(row => row.Path, StringComparer.Ordinal).Select(Row)),
                ["changed"] = new JArray(changed),
                ["removed"] = new JArray(old.Values.Where(row => !now.ContainsKey(row.Path)).OrderBy(row => row.Path, StringComparer.Ordinal).Select(Row)),
            };
        }

        // Block number ranges of SafetySettings.AssignmentOfBlockNumbers: FB, FC and DB, each from..to.
        internal sealed class NumberRange
        {
            internal string Kind;
            internal int? From, To;
            internal bool Valid => From.HasValue && To.HasValue && From.Value >= 1 && To.Value >= From.Value;
        }

        internal static JArray RangeRows(IEnumerable<NumberRange> ranges) => new JArray(ranges.Select(range => new JObject { ["kind"] = range.Kind,
            ["from"] = range.From, ["to"] = range.To, ["valid"] = range.Valid }));

        /// <summary>The block kind a number range covers: FB, FC or DB (every data block kind); OB and anything else is outside the ranges.</summary>
        internal static string NumberKind(string blockType)
        {
            switch (blockType)
            {
                case "FB": return "FB";
                case "FC": return "FC";
                case "GlobalDB": case "InstanceDB": case "ArrayDB": case "DB": return "DB";
                default: return null;
            }
        }

        /// <summary>Standard blocks whose number lies in a reserved range of their kind, ordered by kind and number.
        /// rows: (path, name, block type such as FB/FC/GlobalDB/InstanceDB, number, programming language).</summary>
        internal static List<JObject> StandardBlocksInRanges(IEnumerable<NumberRange> ranges, IEnumerable<(string Path, string Name, string Type, int Number, string Language)> rows)
        {
            var valid = ranges.Where(range => range.Valid).ToArray();
            var found = new List<(string Kind, int Number, JObject Row)>();
            foreach (var row in rows)
            {
                string kind = NumberKind(row.Type);
                if (kind == null || IsSafetyLanguage(row.Language)) continue;
                var range = valid.FirstOrDefault(r => r.Kind == kind && row.Number >= r.From.Value && row.Number <= r.To.Value);
                if (range == null) continue;
                found.Add((kind, row.Number, new JObject { ["path"] = row.Path, ["name"] = row.Name, ["type"] = row.Type, ["number"] = row.Number,
                    ["programmingLanguage"] = row.Language, ["range"] = kind + " " + range.From.Value + ".." + range.To.Value }));
            }
            return found.OrderBy(item => item.Kind, StringComparer.Ordinal).ThenBy(item => item.Number).Select(item => item.Row).ToList();
        }
    }
}
