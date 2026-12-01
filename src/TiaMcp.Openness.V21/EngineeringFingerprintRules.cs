#nullable disable
using System;
using TiaMcp.Model;

namespace TiaMcp.Openness.V21
{
    internal static class EngineeringFingerprintRules
    {
        // Native system-group provenance comes from typed traversal, not a block
        // name or a caller-supplied path. Protected derived blocks have no editable
        // source here; their generated payload checksums may be unavailable after
        // a successful safety compile. Never apply this exclusion to user blocks.
        internal static Content<T> ReadBlockContent<T>(bool nativeSystemGroup, bool knowHowProtected, bool consistent, bool hasSafetySignatureCoverage, string path, Func<T> readNativeFingerprints, bool target = true, bool generatedSourceTarget = false) where T : class
        {
            if (nativeSystemGroup && knowHowProtected && hasSafetySignatureCoverage)
            {
                string scope = ObjectIdentity.ScopePath(ObjectIdentity.PlcPath(path), path);
                if (scope == null || !path.StartsWith(scope + "/blocks/systemGroups/", StringComparison.Ordinal))
                    throw new InvalidOperationException("Native generated-block provenance does not match its canonical software path.");
                return new Content<T> { Mode = "protectedGeneratedMetadata", Payload = null };
            }
            // Native errors for editable/user blocks intentionally propagate. An
            // inconsistent source block must not acquire a weaker recovery guard:
            // an inconsistent target refuses, and an inconsistent bystander (#221) is
            // covered by its metadata only, which the change's coverage lists and which
            // refuses automatic whole-project restore of that change.
            if (!consistent && !target) return new Content<T> { Mode = "inconsistentMetadataOnly", Payload = null };
            // An inconsistent SCL/STL target of source_upsert: TIA exports neither its XML nor native fingerprints, but the
            // change replaces it from source, and its generated source was retained as the backup at preparation. Its
            // identity, language, consistency and modification time stay in the fingerprint; the recovery archive restores it.
            if (!consistent && generatedSourceTarget) return new Content<T> { Mode = "inconsistentTargetGeneratedSource", Payload = null };
            if (!consistent) throw new BridgeException("FingerprintUnavailable", "An editable/user block is inconsistent; a reliable native payload fingerprint cannot be established: " + path);
            T payload = readNativeFingerprints();
            return new Content<T> { Mode = payload == null ? "metadataNoNativeProvider" : "nativeFingerprints", Payload = payload };
        }

        // Library changes compile every device after their native mutation, so an inherited inconsistent PLC data
        // type would fail only after the checkpoint. It is refused before any write; other change kinds are unaffected.
        internal static T RequireConsistentType<T>(string kind, Func<bool> consistent, string path, T entry)
        {
            if (kind == "library" && !consistent()) throw new BridgeException("InheritedDiagnostics", "A PLC data type is inconsistent before this library change; fix and compile it first. Nothing was checkpointed or changed: " + path);
            return entry;
        }

        // Openness cannot export a know-how protected block, so a protected in-work test instance is pinned by
        // its native fingerprints instead (the project fingerprint already covers protected user blocks this way).
        internal static Content<string> ReadInWorkBlockContent(bool knowHowProtected, Func<string> exportHash, Func<string> nativeFingerprints)
        {
            if (!knowHowProtected) return new Content<string> { Mode = "nativeExport", Payload = exportHash() };
            string fingerprints = nativeFingerprints();
            if (fingerprints == null) throw new BridgeException("LibraryContentFingerprintUnavailable", "A know-how protected in-work test instance exposes no native fingerprint provider, and Openness cannot export protected content.");
            return new Content<string> { Mode = "protectedNativeFingerprints", Payload = fingerprints };
        }

        internal sealed class Content<T> where T : class
        {
            internal string Mode;
            internal T Payload;
        }
    }
}
