using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Siemens.Engineering.SW.Blocks;
using static TiaMcp.Openness.V21.ChangeArguments;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        // source_upsert with payload.patch instead of payload.source: {blockPath (or blockName with scopePath), patch: {baseSha256,
        // edits}}. The block's source is generated here, inside preparation, with the native call of block_read
        // format=generatedSource; a different SHA-256 refuses (SourcePatchBaseMismatch), and so does any edited line whose
        // current text differs from its expected text (SourcePatchLineMismatch). The patched text then takes the ordinary
        // source_upsert path, with language and expectedBlockNames derived from the block. Works for consistent and
        // inconsistent SCL/STL code blocks alike; the inconsistent one keeps its generated-source backup and metadata fingerprint.
        private JObject PrepareSourcePatch(EngineeringChange change, PlcSelection plc, JObject payload, JObject preview, out BlockEntry block)
        {
            var patch = payload["patch"] as JObject ?? throw new BridgeException("InvalidRequest", "patch must be an object {baseSha256, edits}.");
            foreach (string name in SourcePatchRules.ReplacedFields)
                if (payload[name] != null) throw new BridgeException("InvalidRequest", "A patch payload carries no " + name + "; the worker generates the block's source itself. Send either source or patch.");
            if (string.IsNullOrWhiteSpace(payload.Value<string>("blockPath")) && string.IsNullOrWhiteSpace(payload.Value<string>("blockName")))
                throw new BridgeException("InvalidRequest", "A patch names its block with blockPath, or blockName (with scopePath when the name is not unique).");
            string baseSha256 = SourcePatchRules.BaseSha256(patch);
            var edits = SourcePatchRules.ParseEdits(patch);
            // The payload scopePath, else the top-level one (PrepareMutationScope refuses the two disagreeing later).
            var target = ResolveObjectTarget(new JObject { ["projectName"] = plc.Project.Name, ["plcPath"] = plc.Path, ["kind"] = "block",
                ["objectPath"] = payload["blockPath"], ["name"] = payload["blockName"],
                ["scopePath"] = payload.Value<string>("scopePath") ?? change.Selector.Value<string>("scopePath"), ["namespace"] = payload["namespace"] });
            block = target.Block ?? throw new BridgeException("BlockNotFound", "The patch target is not a block.");
            if (block.Item.IsKnowHowProtected) throw new BridgeException("ProtectedObject", "Know-how protected block cannot be changed: " + block.Item.Name);
            string language = block.Item.ProgrammingLanguage.ToString();
            if (block.Item is DataBlock || (language != "SCL" && language != "STL"))
                throw new BridgeException("UnsupportedLanguage", "A source patch covers SCL and STL code blocks (FB, FC, OB); " + block.Item.Name + " is " + (block.Item is DataBlock ? "a DB" : language) +
                    ". Send a DB's whole source, and edit graphical blocks with the typed or structured kinds.");
            string sourceLanguage = language == "STL" ? "STL" : "SCL";
            if (payload["language"] != null && !string.Equals(NativeSourceLanguage(payload.Value<string>("language")), sourceLanguage, StringComparison.Ordinal))
                throw new BridgeException("LanguageConversionNotSupported", "A patch keeps the block's language " + sourceLanguage + "; omit language or give that one.");
            if (payload["expectedBlockNames"] != null)
            {
                var named = ChangeNames(payload, "expectedBlockNames");
                if (named.Length != 1 || !string.Equals(named[0], block.Item.Name, StringComparison.Ordinal))
                    throw new BridgeException("SourceScopeMismatch", "A patch regenerates exactly its own block " + block.Item.Name + "; omit expectedBlockNames or name that block only.");
            }

            string generated = GenerateBlockSourceInChange(plc, block, change.Directory, "patch-base-", "the block's source cannot be generated for a patch");
            if (!File.Exists(generated) || new FileInfo(generated).Length == 0)
                throw new BridgeException("GeneratedSourceUnavailable", "TIA generated no source for " + block.Item.Name + "; a patch needs its generated source. Nothing was changed.");
            byte[] bytes = File.ReadAllBytes(generated);
            string actual = SourcePatchRules.Sha256(bytes);
            var baseArtifact = ChangeArtifact(generated);
            try { SourcePatchRules.RequireBase(baseSha256, actual); }
            catch (BridgeException error)
            {
                throw new BridgeException(error.Code, error.Message, new JObject { ["blockPath"] = block.Path, ["expectedSha256"] = baseSha256, ["actualSha256"] = actual,
                    ["generatedSource"] = baseArtifact, ["reread"] = new JObject { ["tool"] = "block_read", ["format"] = "generatedSource", ["blockPath"] = block.Path } });
            }
            string extension = Path.GetExtension(generated);
            SourcePatchRules.Result result;
            try { result = SourcePatchRules.Apply(SourcePatchRules.Decode(bytes), edits, SafeFileName(block.Item.Name) + extension); }
            catch (BridgeException error) when (error.Code == "SourcePatchLineMismatch")
            { throw new BridgeException(error.Code, error.Message, new JObject { ["blockPath"] = block.Path, ["baseSha256"] = actual, ["generatedSource"] = baseArtifact }); }

            string diffPath = Path.Combine(change.Directory, "source-patch.diff");
            File.WriteAllText(diffPath, result.Diff, new UTF8Encoding(false));
            var summary = new JObject
            {
                ["blockPath"] = block.Path, ["blockName"] = block.Item.Name, ["programmingLanguage"] = language,
                ["baseSha256"] = actual, ["base"] = baseArtifact,
                ["editCount"] = result.EditCount, ["linesRemoved"] = result.Removed, ["linesAdded"] = result.Added,
                ["lineCountBefore"] = result.LineCountBefore, ["lineCountAfter"] = result.LineCountAfter,
                ["diffArtifact"] = ChangeArtifact(diffPath),
            };
            if (result.Diff.Length <= SourcePatchRules.MaxInlineDiff) summary["diff"] = result.Diff;
            else summary["diffOmitted"] = "larger than " + SourcePatchRules.MaxInlineDiff / 1024 + " KiB; read diffArtifact";
            preview["sourcePatch"] = summary;

            var effective = (JObject)payload.DeepClone();
            effective.Remove("patch");
            effective["language"] = sourceLanguage;
            effective["source"] = result.Text;
            effective["expectedBlockNames"] = new JArray(block.Item.Name);
            return effective;
        }

        // After the ordinary preparation: the requested source file as written, and whether an inconsistent target's
        // generated-source backup (a second generation in the same preparation) has the same bytes as the patch base.
        private static void CompleteSourcePatchPreview(EngineeringChange change, BlockEntry block, JObject preview)
        {
            var summary = (JObject)preview["sourcePatch"];
            summary["requested"] = ChangeArtifact(change.InputPath);
            var backup = change.Backups.OfType<JObject>().FirstOrDefault(b => b.Value<string>("role") == "generated-source" && b.Value<string>("blockPath") == block.Path);
            if (backup != null) summary["backupMatchesBase"] = backup["artifact"].Value<string>("sha256") == summary.Value<string>("baseSha256");
            ((JArray)preview["warnings"]).Add("The source was generated from the block at preparation and patched by line; preview.sourcePatch.diff shows every changed line. " +
                "Regeneration replaces the whole block from the patched source, as any source_upsert does.");
        }

        private static string NativeSourceLanguage(string language)
        {
            string upper = (language ?? "").ToUpperInvariant();
            return upper == "AWL" ? "STL" : upper;
        }
    }
}
