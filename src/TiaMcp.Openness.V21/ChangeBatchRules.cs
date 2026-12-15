#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    // payload.items on the simple single-object kinds: every item is one ordinary payload of that kind, prepared with that
    // kind's own checks against the unchanged project, and all items share one fingerprint check, checkpoint archive,
    // compile pair and save. tag_set has its own batch (TagBatchRules), which also preflights every item again at apply.
    // Refusals name the item index in their message (the rules are also compiled into tests whose BridgeException has no details).
    internal static class ChangeBatchRules
    {
        internal const int MaxItems = 100;

        // Kinds whose items are independent of each other once no two items share a target or a new name. Three kinds need a
        // stricter rule to be independent: block_number_set (no two items may take one number of one block kind),
        // group_create (no two items may create one name under one parent; a parent another item creates does not exist yet
        // and refuses at that item's own prepare) and group_rename (as before, and no item's group may lie inside another
        // item's, whose rename would move its path). block_delete is batched: each item's dependency scan runs against the
        // unchanged project (all items read one shared export, BatchDependencyScan), so a block referenced by another block
        // of the same batch is still refused (delete the
        // referencing block in an earlier change); the result never depends on the order of deletes. The structured block
        // edits batch with one item per block (see StructuredKinds). Deletions of types and groups (nesting), typed graphical
        // edits and GRAPH imports (their own readbacks), and the other XML import kinds are not batched. block_import_xml batches
        // one document per item for the reason source_upsert does: one document already carries several blocks, but they are
        // imported into one block group, so blocks of different groups need one item each. An item replaces whole blocks, so it
        // carries any number of changed networks; several graphical items on one block are not offered, because they would have
        // to edit one export in order and the result would depend on that order. No block and no explicit block number may be
        // declared by two items (RequireDistinctBlocks, RequireDistinctBlockNumbers).
        // source_upsert batches one source per item. One source already carries several blocks, but TIA generates every block
        // of one external source into one block group (GenerateBlocksFromSource takes one group, and GroupMismatch refuses a
        // source whose existing blocks sit in different groups), so blocks of different groups need one source each. The
        // items may sit in different groups of one software scope; no block may be declared by two items (RequireDistinctBlocks),
        // and the native SIMATIC SD route stays a change of its own. to_parameters batches one technology object per item in
        // the selected PLC (its software root is the batch scope); no object may be named by two items.
        internal static readonly string[] Kinds =
        {
            "constant_set", "tag_create", "constant_create", "tag_delete", "constant_delete",
            "tag_table_create", "tag_table_rename", "block_rename", "block_attributes_set", "type_rename",
            "block_number_set", "group_create", "group_rename", "block_delete",
            "call_parameter_set", "graphical_operand_set", "graphical_network_patch", "graphical_network_insert",
            "source_upsert", "to_parameters", "block_import_xml",
        };

        /// <summary>Kinds whose items edit technology objects: they have no software scope of their own, so the batch takes
        /// the selected PLC's root as its scope, and two items may not name one object.</summary>
        internal static bool IsTechnology(string kind) => kind == "to_parameters";

        // Structured block edits: each item rewrites one block's exported XML, so items must name different blocks, the
        // preflight re-edits in its own directory, and the native-preservation readback runs once per item.
        internal static readonly string[] StructuredKinds = { "call_parameter_set", "graphical_operand_set", "graphical_network_patch", "graphical_network_insert" };

        internal static bool IsStructured(string kind) => StructuredKinds.Contains(kind, StringComparer.Ordinal);

        /// <summary>Kinds whose apply-time preflight writes a prepared input file (a structured edit's requested XML, a source
        /// item's requested source or XML) and therefore runs in a directory of its own, so the item's previewed input stays untouched.</summary>
        internal static bool PreflightsApart(string kind) => IsStructured(kind) || kind == "source_upsert" || kind == "block_import_xml";

        /// <summary>Refuses a source_upsert batch in which two items declare the same block (namespace and name, ignoring case),
        /// or an item uses the native SIMATIC SD route, which imports one explicit new block per document as a change of its own.</summary>
        /// <param name="items">Per item: its payload language (null for a patch item), the namespace its source declares and its block names.</param>
        internal static void RequireDistinctBlocks(IReadOnlyList<(string Language, string Namespace, string[] Names)> items)
        {
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < items.Count; index++)
            {
                if (string.Equals(items[index].Language, "SIMATIC_SD", StringComparison.OrdinalIgnoreCase))
                    throw new BridgeException("InvalidRequest", "items[" + index + "] uses the SIMATIC_SD route, which imports one new block per change; prepare it as a source_upsert of its own. Nothing was written.");
                foreach (string name in items[index].Names ?? Array.Empty<string>())
                {
                    string key = (items[index].Namespace ?? "") + "\n" + name;
                    if (seen.TryGetValue(key, out int first))
                        throw new BridgeException("InvalidRequest", "items[" + first + "] and items[" + index + "] both declare block " + name + "; a block comes from one item only. Nothing was written.");
                    seen.Add(key, index);
                }
            }
        }

        /// <summary>Refuses a block_import_xml batch in which two items declare the same explicit number for blocks of one kind
        /// (FB, FC, OB, DB). Each item checks its numbers against the unchanged project only, so this is the cross-item half.</summary>
        /// <param name="items">Per item: the number key (block kind and number) of every block that names an explicit Number.</param>
        internal static void RequireDistinctBlockNumbers(IReadOnlyList<string[]> items)
        {
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int index = 0; index < items.Count; index++)
                foreach (string key in (items[index] ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal))
                {
                    if (seen.TryGetValue(key, out int first))
                        throw new BridgeException("BlockNumberCollision", "items[" + first + "] and items[" + index + "] both import a block numbered " + key + ". Remove the explicit Number from one of them. Nothing was written.");
                    seen.Add(key, index);
                }
        }

        /// <summary>The kinds whose apply code keeps a batch's shared block index exact across its writes
        /// (OpennessSession.BatchLookups.cs), so the index stays on while their items are written: block_number_set takes the
        /// verified new number into it, block_attributes_set writes nothing it holds (no name, namespace, group or number), and
        /// block_rename and block_delete drop it right after their write, before their readback. For every other kind the index
        /// is switched off before the first write and each write reads natively; preparation and the apply preflight write
        /// nothing and use it for every kind.</summary>
        internal static readonly string[] BlockIndexDuringWrites = { "block_number_set", "block_attributes_set", "block_rename", "block_delete" };

        internal static bool KeepsBlockIndexDuringWrites(string kind) => BlockIndexDuringWrites.Contains(kind, StringComparer.Ordinal);

        /// <summary>The kinds whose apply code keeps a batch's shared tag and constant names of the scope (BatchSymbolIndex)
        /// exact across its writes, so the name collision check before each write reads it: tag_create and constant_create add
        /// the created name after its readback, constant_set replaces a renamed constant's name after its readback. For every
        /// other kind it is switched off before the first write.</summary>
        internal static readonly string[] SymbolIndexDuringWrites = { "tag_create", "constant_create", "constant_set" };

        internal static bool KeepsSymbolIndexDuringWrites(string kind) => SymbolIndexDuringWrites.Contains(kind, StringComparer.Ordinal);

        /// <summary>The kinds whose apply code keeps a batch's shared dependency scan (BatchDependencyScan) exact across its
        /// writes, so the dependency check before each delete reads it: block_delete removes the deleted block's row after its
        /// readback (and exports again any block that turned inconsistent), tag_delete and constant_delete export the changed
        /// table again before its next use. For every other kind it is switched off before the first write.</summary>
        internal static readonly string[] DependencyScanDuringWrites = { "block_delete", "tag_delete", "constant_delete" };

        internal static bool KeepsDependencyScanDuringWrites(string kind) => DependencyScanDuringWrites.Contains(kind, StringComparer.Ordinal);

        /// <summary>The per-item progress of a batch phase that progress.json carries as batchProgress, written before each item
        /// and once after the last (OpennessSession.ChangeBatch.cs). Diagnostic only, and cheap to write: no native read.</summary>
        /// <param name="stage">prepare, preflight or write.</param>
        /// <param name="completed">Items finished in this phase.</param>
        /// <param name="total">Items of the batch.</param>
        /// <param name="elapsedMilliseconds">Time since the phase's first item started.</param>
        /// <param name="lastItemMilliseconds">Duration of the item finished last; null before the first.</param>
        /// <param name="nowUtc">The time of the record.</param>
        internal static JObject ItemProgress(string stage, int completed, int total, long elapsedMilliseconds, long? lastItemMilliseconds, DateTime nowUtc)
        {
            if (total < 1 || completed < 0 || completed > total) throw new ArgumentOutOfRangeException(nameof(completed), "completed must lie in 0.." + total + ".");
            long? average = completed == 0 ? (long?)null : elapsedMilliseconds / completed;
            return new JObject
            {
                ["stage"] = stage, ["completedItems"] = completed, ["totalItems"] = total,
                // The item running now: its index in payload.items, or null once every item of the phase is done.
                ["currentIndex"] = completed < total ? (JToken)completed : JValue.CreateNull(),
                ["elapsedMilliseconds"] = elapsedMilliseconds,
                ["lastItemMilliseconds"] = lastItemMilliseconds,
                ["averageItemMilliseconds"] = average,
                // A plain extrapolation from the items done so far; items of one batch can differ widely.
                ["estimatedRemainingMilliseconds"] = average == null ? null : average * (total - completed),
                ["updatedAtUtc"] = nowUtc.ToUniversalTime().ToString("O"),
            };
        }

        internal static bool HasItems(JObject payload) => payload?["items"] != null && payload["items"].Type != JTokenType.Null;

        /// <summary>True for a batch of one of <see cref="Kinds"/>. A payload with items on any other kind but tag_set refuses.</summary>
        internal static bool IsBatch(string kind, JObject payload)
        {
            if (!HasItems(payload) || kind == "tag_set") return false;
            if (!Kinds.Contains(kind, StringComparer.Ordinal))
                throw new BridgeException("InvalidRequest", "payload.items is supported by tag_set, " + string.Join(", ", Kinds) + " only.");
            return true;
        }

        /// <summary>One payload per item. Beside items the batch payload may carry only scopePath, which every item inherits.</summary>
        internal static JObject[] Members(JObject payload)
        {
            var other = payload.Properties().Select(p => p.Name).FirstOrDefault(name => name != "items" && name != "scopePath");
            if (other != null) throw new BridgeException("InvalidRequest", "A payload with items may carry only items and scopePath; move " + other + " into each item.");
            if (!(payload["items"] is JArray array) || array.Count < 1 || array.Count > MaxItems)
                throw new BridgeException("InvalidRequest", "items must be an array of 1.." + MaxItems + " payloads of this kind.");
            string scope = payload["scopePath"]?.Type == JTokenType.String ? payload.Value<string>("scopePath") : null;
            if (payload["scopePath"] != null && payload["scopePath"].Type != JTokenType.Null && string.IsNullOrWhiteSpace(scope))
                throw new BridgeException("InvalidRequest", "scopePath must be a nonempty string.");
            var result = new JObject[array.Count];
            for (int index = 0; index < array.Count; index++)
            {
                if (!(array[index] is JObject item) || item.Count == 0) throw new BridgeException("InvalidRequest", "items[" + index + "] must be a nonempty object.");
                if (item["items"] != null) throw new BridgeException("InvalidRequest", "items[" + index + "] cannot itself carry items.");
                var member = (JObject)item.DeepClone();
                if (scope != null)
                {
                    if (member["scopePath"] != null && (member["scopePath"].Type != JTokenType.String || member.Value<string>("scopePath") != scope))
                        throw new BridgeException("ScopeMismatch", "items[" + index + "] names another scopePath than the batch.");
                    member["scopePath"] = scope;
                }
                result[index] = member;
            }
            return result;
        }

        /// <summary>The name an item gives an object, or null: a created or renamed tag, constant, tag table, block or type.</summary>
        internal static string ProducedName(string kind, JObject member)
        {
            switch (kind)
            {
                case "constant_set": return Text((member["attributes"] as JObject)?["Name"]);
                case "tag_create": case "constant_create": return Text(member["name"]);
                case "tag_table_create": return Text(member["tagTableName"]);
                case "tag_table_rename": case "block_rename": case "type_rename": return Text(member["newName"]);
                default: return null;
            }
        }

        /// <summary>Refuses a batch in which two items edit the same object or give two objects the same name. A name another item
        /// frees is still taken (the item's own prepare refuses it against the unchanged project), so the result never depends on
        /// the order of writes.</summary>
        /// <param name="items">Per item: the resolved identity of the object it edits (null when it creates one) and the name
        /// space plus name it produces (null when it produces none).</param>
        /// <param name="producedCode">The refusal code for two items producing the same thing.</param>
        /// <param name="producedWhat">What they produce, for the message: a name or a block number.</param>
        internal static void RequireDistinct(IEnumerable<(string Target, string Produced)> items, string producedCode = "ObjectExists", string producedWhat = "name")
        {
            var targets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var produced = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int index = 0;
            foreach (var (target, name) in items)
            {
                if (target != null)
                {
                    if (targets.TryGetValue(target, out int first))
                        throw new BridgeException("InvalidRequest", "items[" + first + "] and items[" + index + "] edit the same object; merge them into one item. Nothing was written.");
                    targets.Add(target, index);
                }
                if (name != null)
                {
                    if (produced.TryGetValue(name, out int first))
                        throw new BridgeException(producedCode, "items[" + first + "] and items[" + index + "] request the same " + producedWhat + ". Nothing was written.");
                    produced.Add(name, index);
                }
                index++;
            }
        }

        /// <summary>The group a group_rename item edits, as group kind and path; null for any other kind.</summary>
        internal static string GroupTarget(string kind, JObject member)
        {
            string path = Text(member["groupPath"]);
            return kind == "group_rename" && path != null ? GroupKey(member, path.TrimEnd('/')) : null;
        }

        /// <summary>The sibling name a group item produces: group kind, parent path and name. group_create names its parent
        /// in groupPath; group_rename names the group itself, whose parent is the path without its last segment.</summary>
        internal static string GroupProduced(string kind, JObject member)
        {
            string path = Text(member["groupPath"])?.TrimEnd('/'), name = Text(member["name"]);
            if ((kind != "group_create" && kind != "group_rename") || path == null || name == null) return null;
            if (kind == "group_rename") path = path.Substring(0, Math.Max(0, path.LastIndexOf('/')));
            return GroupKey(member, path) + "\n" + name;
        }

        /// <summary>Refuses a group_rename batch in which one item's group lies inside another item's: renaming the outer
        /// group changes the inner group's path, so the inner item would no longer resolve after the first write.</summary>
        /// <param name="targets">Per item its <see cref="GroupTarget"/>.</param>
        internal static void RequireUnnested(IReadOnlyList<string> targets)
        {
            for (int outer = 0; outer < targets.Count; outer++)
                for (int inner = 0; inner < targets.Count; inner++)
                    if (outer != inner && targets[outer] != null && targets[inner] != null && targets[inner].StartsWith(targets[outer] + "/", StringComparison.OrdinalIgnoreCase))
                        throw new BridgeException("InvalidRequest", "items[" + inner + "] renames a group inside the group that items[" + outer + "] renames; rename nested groups in separate changes. Nothing was written.");
        }

        private static string GroupKey(JObject member, string path) => "group\n" + Text(member["groupKind"]) + "\n" + path;

        private static string Text(JToken value) => value?.Type == JTokenType.String ? value.Value<string>() : null;
    }
}
