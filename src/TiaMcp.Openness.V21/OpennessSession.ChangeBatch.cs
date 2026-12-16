using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // payload.items on the kinds of ChangeBatchRules: each item is prepared as its own member change with that kind's
        // ordinary checks, and the members apply one after the other under the parent's single checkpoint, compile and save.
        private JObject PrepareChangeBatch(EngineeringChange change, Project project)
        {
            var payloads = ChangeBatchRules.Members(change.Payload);
            var preview = new JObject { ["effects"] = new JArray(), ["warnings"] = new JArray() };
            var rows = new JArray();
            var members = new List<EngineeringChange>();
            // Every item keeps all of its own checks; they read the PLC selection, its scopes and its blocks from one shared
            // walk (OpennessSession.BatchLookups.cs). Preparation writes nothing, so the walk stays exact for every item.
            // The state the items are checked against; the apply may skip its preflight while the project keeps it.
            change.BatchItemsCheckedState = ReadSaveState(project);
            change.BatchItemsCheckedDrops = _projectContentDrops;
            using (var shared = BeginBatchLookups(project))
            {
                MeasureChange(change, "batch-items-prepare", () => { PrepareBatchItems(change, project, payloads, rows, members); return true; });
                RecordBatchLookups(change, "batch-items-prepare", shared.Lookups, payloads.Length);
            }
            var scopes = members.Select(m => m.ScopePath).Distinct(StringComparer.Ordinal).ToArray();
            if (scopes.Length != 1 || scopes[0] == null) throw new BridgeException("ScopeMismatch", "The items span multiple software scopes; split the change per scope. Nothing was written.");
            RequireIndependentItems(members);
            change.ScopePath = scopes[0];
            change.Selector["scopePath"] = change.ScopePath;
            var groups = members.Select(m => m.GroupPath).Distinct(StringComparer.Ordinal).ToArray();
            change.GroupPath = groups.Length == 1 ? groups[0] : change.ScopePath;
            var namespaces = members.Select(m => m.Namespace ?? "").Distinct(StringComparer.Ordinal).ToArray();
            change.Namespace = namespaces.Length == 1 ? namespaces[0] : "";
            // The union: target blocks for the fingerprint, and the change's own objects for the compile comparison.
            change.BlockNames = members.SelectMany(m => m.BlockNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            change.ObjectNames = members.SelectMany(m => m.ObjectNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // source_upsert items: an inconsistent target backed up as generated source is fingerprinted by metadata in the
            // parent's fingerprint too, so the stale-revision check and the outcome cover every item's targets.
            var generated = members.Where(m => m.GeneratedSourceTargets != null).SelectMany(m => m.GeneratedSourceTargets).ToArray();
            if (generated.Length > 0) change.GeneratedSourceTargets = new HashSet<string>(generated, StringComparer.OrdinalIgnoreCase);
            change.BatchMembers = members;
            preview["items"] = rows;
            ((JArray)preview["effects"]).Add(new JObject { ["action"] = change.Kind, ["itemCount"] = members.Count, ["items"] = "preview.items lists every item with its own effects." });
            ((JArray)preview["warnings"]).Add("All " + members.Count + " items share one checkpoint archive, one compile and one save. A refusal on any item at preparation refuses the whole change. " +
                "At apply each item repeats its own checks before the first write (a source_upsert batch skips that while the project stays in the saved state it had at preparation, with --enable-fingerprint-reuse); a failure after the first write leaves the whole change recovery_required, except that a block_import_xml batch whose import TIA refuses is rolled back in place when it can (rolled_back).");
            return preview;
        }

        private void PrepareBatchItems(EngineeringChange change, Project project, JObject[] payloads, JArray rows, List<EngineeringChange> members)
        {
            // The offline structure check of every item first, so a broken item refuses before any item exports its targets.
            if (change.Kind == "block_import_xml")
                for (int index = 0; index < payloads.Length; index++)
                {
                    try { EngineeringSources.RequireConnectedNetworks(EngineeringSources.ReadXml(ChangeText(payloads[index], "xml", 2 * 1024 * 1024))); }
                    catch (Exception error) { throw BatchItemFailure(error, index, "The whole change is refused; nothing was written."); }
                }
            var progress = new BatchItemReporter(change, "prepare", payloads.Length);
            for (int index = 0; index < payloads.Length; index++)
            {
                progress.Begin(index);
                var member = new EngineeringChange
                {
                    Id = change.Id, Kind = change.Kind, Payload = payloads[index], Directory = Path.Combine(change.Directory, "items", index.ToString("000")),
                    ProjectPath = change.ProjectPath, ProjectName = change.ProjectName, Selector = (JObject)change.Selector.DeepClone(),
                    State = "preparing", PreparedProcessId = change.PreparedProcessId, BatchIndex = index
                };
                Directory.CreateDirectory(member.Directory);
                JObject row;
                try { row = PrepareEngineeringMutation(member, project); }
                catch (Exception error) { throw BatchItemFailure(error, index, "The whole change is refused; nothing was written."); }
                TechnologyBatchScope(member);
                row["index"] = index;
                row["payload"] = PreviewPayload(member);
                rows.Add(row);
                members.Add(member);
                foreach (var backup in member.Backups) { var copy = (JObject)backup.DeepClone(); copy["index"] = index; change.Backups.Add(copy); }
            }
            progress.Finish();
        }

        private void ApplyChangeBatch(EngineeringChange change, Project project)
        {
            // A fresh shared walk for the apply (OpennessSession.BatchLookups.cs), never the preparation's: the project was
            // checked against the fingerprint, saved and archived since. It ends with the last item. The preflight builds what
            // the kind's checks read (block index, type index, scope names, dependency scan, F-I/O ranges) once for all items.
            using (var shared = BeginBatchLookups(project))
            {
                string preflightReason = FingerprintContentRules.BatchPreflightRunReason(change.ReuseProjectContent, change.Kind,
                    change.BatchItemsCheckedState, change.BatchItemsCheckedDrops, ReadSaveState(project), _projectContentDrops);
                if (preflightReason == null)
                {
                    // Nothing the items' checks read can have changed since preparation (BatchPreflightRunReason).
                    change.Stages.Add("batch_items_preflight_skipped");
                    change.Readbacks.Add(new JObject { ["role"] = "batch-items-preflight-skipped", ["basis"] = "saveStateUnchangedSincePrepare",
                        ["note"] = "The project was in the same saved state (TIA process, path, LastModified, no unsaved edits) when the items were checked at preparation and right before the first write, and no other worker operation ran in between; the items were not prepared again." });
                }
                else
                {
                    MeasureChange(change, "batch-items-preflight", () => { PreflightBatchItems(change, project); return true; });
                    RecordBatchLookups(change, "batch-items-preflight", shared.Lookups, change.BatchMembers.Count);
                    if (change.ReuseProjectContent) change.PhaseTimings.OfType<JObject>().Last()["ranBecause"] = preflightReason;
                }
                // Nothing was written yet. From the first write on, each shared structure stays on only for the kinds whose
                // apply keeps it exact (ChangeBatchRules.*DuringWrites); the F-I/O ranges stay for all, as no kind writes hardware.
                var kept = KeepSharedLookupsForWrites(shared.Lookups, change.Kind);
                MeasureChange(change, "batch-items-write", () => { WriteBatchItems(change, project); return true; });
                RecordBatchLookups(change, "batch-items-write", shared.Lookups, change.BatchMembers.Count);
                var written = change.PhaseTimings.OfType<JObject>().Last();
                written["blockIndexDuringWrites"] = kept.Value<bool>("blockIndex");
                written["sharedDuringWrites"] = kept;
            }
            // Every kind's apply reads its own write back before it returns.
            change.Readbacks.Add(new JObject { ["role"] = "batch-items-applied", ["verifiedItems"] = change.BatchMembers.Count });
            // block_import_xml only checks that its blocks exist at the write; its content readback runs after the compile
            // (block_import_content_verified), so a batch without compile reports notRecorded like a single import.
            if (change.Kind != "block_import_xml") change.Stages.Add("batch_items_verified");
        }

        private void PreflightBatchItems(EngineeringChange change, Project project)
        {
            // Group preflight: every item is prepared once more, with all of its kind's checks and without backup exports,
            // against the project as it is now, before the first item is written. The stale-revision fingerprint was just
            // checked, but it does not cover everything a kind's own checks read (a tag's safety flag, a dependency scan).
            var probes = new List<EngineeringChange>();
            var progress = new BatchItemReporter(change, "preflight", change.BatchMembers.Count);
            for (int index = 0; index < change.BatchMembers.Count; index++)
            {
                progress.Begin(index);
                var member = change.BatchMembers[index];
                var probe = new EngineeringChange
                {
                    // A source patch item is preflighted with the source it was prepared to: its base hash was bound at
                    // preparation and the stale-revision fingerprint was just checked, so it is not generated again here.
                    Id = member.Id, Kind = member.Kind, Payload = (JObject)(member.EffectivePayload ?? change.Payload["items"][index]).DeepClone(),
                    // A structured edit re-exports and re-edits its block, and a source item writes its requested source; neither
                    // may overwrite the item's prepared input.
                    Directory = ChangeBatchRules.PreflightsApart(member.Kind) ? Directory.CreateDirectory(Path.Combine(member.Directory, "preflight-" + Guid.NewGuid().ToString("N").Substring(0, 8))).FullName : member.Directory,
                    ProjectPath = member.ProjectPath, ProjectName = member.ProjectName, Selector = (JObject)change.Selector.DeepClone(),
                    State = "preparing", PreparedProcessId = member.PreparedProcessId, PreflightOnly = true
                };
                if (probe.Payload["scopePath"] == null) probe.Payload["scopePath"] = change.ScopePath;
                // The item's blockPath as its preparation resolved it: a relative one resolved again against the batch scope could differ.
                if (probe.Payload["blockPath"] != null && member.Payload["blockPath"]?.Type == JTokenType.String) probe.Payload["blockPath"] = member.Payload["blockPath"];
                try { PrepareEngineeringMutation(probe, project); }
                catch (Exception error) { throw BatchItemFailure(error, index, "The preflight of all items refused the change before any item was written."); }
                TechnologyBatchScope(probe);
                if (probe.ScopePath != change.ScopePath)
                    throw new BridgeException("PreviewStale", "items[" + index + "] resolves to another software scope than at preparation. No item was written.");
                probes.Add(probe);
            }
            progress.Finish();
            RequireIndependentItems(probes);
            change.Stages.Add("batch_items_preflighted");
        }

        private void WriteBatchItems(EngineeringChange change, Project project)
        {
            var progress = new BatchItemReporter(change, "write", change.BatchMembers.Count);
            try
            {
                for (int index = 0; index < change.BatchMembers.Count; index++)
                {
                    progress.Begin(index);
                    try { ApplyEngineeringMutation(change.BatchMembers[index], project); }
                    // Native TIA failures are wrapped too: the caller must learn which item failed and how many were written.
                    catch (Exception error)
                    {
                        throw BatchItemFailure(error, index, index == 0 ? "No item was written before it." : "Items 0.." + (index - 1) + " were already written" + (change.Kind == "block_import_xml"
                            ? "; when TIA refused the import itself, the failed apply imports them again from their before-exports (see the change state)." : "; recover from the checkpoint."));
                    }
                    // A source item's temporary external source, removed or left, is reported by the parent, also for the failed item.
                    finally { TemporarySourceRules.Collect(change.BatchMembers[index].Readbacks, change.Readbacks, index); }
                }
            }
            finally { RecordTemporarySourceStage(change); }
            progress.Finish();
        }

        // Per-item progress of one batch phase in progress.json (batchProgress, ChangeBatchRules.ItemProgress): written before
        // each item, so a long phase shows which item runs and how long the finished ones took, and once after the last. One
        // small atomic file replacement per item, no native read and no journal write; a failed write never fails the change.
        private sealed class BatchItemReporter
        {
            private readonly EngineeringChange _change;
            private readonly string _stage;
            private readonly int _total;
            private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
            private long _itemStarted;
            private long? _lastItem;

            internal BatchItemReporter(EngineeringChange change, string stage, int total) { _change = change; _stage = stage; _total = total; }

            internal void Begin(int index)
            {
                long now = _clock.ElapsedMilliseconds;
                if (index > 0) _lastItem = now - _itemStarted;
                _itemStarted = now;
                Report(index, now);
            }

            internal void Finish()
            {
                long now = _clock.ElapsedMilliseconds;
                if (_total > 0) _lastItem = now - _itemStarted;
                Report(_total, now);
            }

            private void Report(int completed, long elapsed)
            {
                if (_total < 1) return;
                _change.BatchProgress = ChangeBatchRules.ItemProgress(_stage, completed, _total, elapsed, _lastItem, DateTime.UtcNow);
                try { SaveChangeProgress(_change); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { /* Diagnostic only; the journal stays authoritative. */ }
            }
        }

        // A technology item has no software scope of its own; the selected PLC's software root is the batch's one scope, so
        // items of one PLC batch and the scope check above holds. The PLC comes from the shared selector of the batch.
        private void TechnologyBatchScope(EngineeringChange member)
        {
            if (ChangeBatchRules.IsTechnology(member.Kind) && member.ScopePath == null) member.ScopePath = SelectPlc(member.Selector).Path;
        }

        private static BridgeException BatchItemFailure(Exception error, int index, string outcome)
        {
            var bridge = error as BridgeException;
            var details = bridge?.Details != null ? (JObject)bridge.Details.DeepClone() : new JObject();
            details["index"] = index;
            // ChangeApply journals a native exception's chain only for an unwrapped exception, so it is kept here.
            if (bridge == null) details["nativeException"] = NativeFailureText.Chain(error);
            return new BridgeException(bridge?.Code ?? "EngineeringError", "items[" + index + "]: " + error.Message + " " + outcome, details);
        }

        // The cross-item rules: no object edited twice, no name or block number produced twice, no renamed group inside another.
        private static void RequireIndependentItems(List<EngineeringChange> members)
        {
            if (members.Count > 0 && members[0].Kind == "source_upsert")
                ChangeBatchRules.RequireDistinctBlocks(members.Select(m => ((m.EffectivePayload ?? m.Payload).Value<string>("language"), m.Namespace, m.BlockNames)).ToList());
            if (members.Count > 0 && members[0].Kind == "block_import_xml")
            {
                ChangeBatchRules.RequireDistinctBlocks(members.Select(m => ((string)null, m.Namespace, m.BlockNames)).ToList());
                ChangeBatchRules.RequireDistinctBlockNumbers(members.Select(m => XmlBlockNumberKeys(EngineeringSources.ReadXml(File.ReadAllText(m.InputPath)))).ToList());
            }
            bool numbers = members.Count > 0 && members[0].Kind == "block_number_set";
            ChangeBatchRules.RequireDistinct(members.Select(m => (DescribeBatchTarget(m), BatchProduced(m))), numbers ? "BlockNumberCollision" : "ObjectExists", numbers ? "block number" : "name");
            ChangeBatchRules.RequireUnnested(members.Select(m => ChangeBatchRules.GroupTarget(m.Kind, m.Payload)).ToArray());
        }

        // The explicit numbers of a block XML document's top-level blocks, keyed per block kind as ValidateXmlBlockNumbers checks them.
        private static string[] XmlBlockNumberKeys(System.Xml.Linq.XDocument document) => document.Root.Elements()
            .Where(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal))
            .Select(e => (Type: e.Name.LocalName.Substring("SW.Blocks.".Length), Number: e.Element("AttributeList")?.Element("Number")?.Value))
            .Where(b => int.TryParse(b.Number, out int n) && n > 0)
            .Select(b => (b.Type == "GlobalDB" || b.Type == "InstanceDB" || b.Type == "ArrayDB" ? "DB" : b.Type) + " " + int.Parse(b.Number)).ToArray();

        // The resolved identity of the object a member edits; creating kinds edit none.
        private static string DescribeBatchTarget(EngineeringChange member)
        {
            switch (member.Kind)
            {
                case "constant_set": case "tag_delete": case "constant_delete":
                    return member.GroupPath + "/" + member.ObjectNames[0] + "\n" + member.Payload.Value<string>("memberName");
                case "call_parameter_set": case "graphical_operand_set": case "graphical_network_patch": case "graphical_network_insert":
                case "block_rename": case "block_attributes_set": case "block_number_set": case "block_delete": return "block\n" + member.Namespace + "\n" + member.BlockNames[0];
                case "type_rename": return "type\n" + member.Namespace + "\n" + member.ObjectNames[0];
                case "tag_table_rename": return "tagTable\n" + member.ObjectNames[0];
                case "to_parameters": return "technology\n" + member.TechnologyPath;
                case "group_rename": return ChangeBatchRules.GroupTarget(member.Kind, member.Payload);
                default: return null;
            }
        }

        // Blocks and types are named per namespace; tags and constants share one name space per software scope, tag tables another.
        // Groups are named per parent group, and a block number is taken per block kind.
        private static string BatchProduced(EngineeringChange member)
        {
            if (member.Kind == "block_number_set") return member.BlockNumberKey;
            if (member.Kind == "group_create" || member.Kind == "group_rename") return ChangeBatchRules.GroupProduced(member.Kind, member.Payload);
            string name = ChangeBatchRules.ProducedName(member.Kind, member.Payload);
            if (name == null) return null;
            return member.Kind == "block_rename" || member.Kind == "type_rename" ? member.Namespace + "\n" + name : name;
        }
    }
}
