using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Core.Engineering;

/// <summary>Large source_upsert/block_import_xml inputs by reference. The Host resolves a committed upload or a file under its
/// artifact directory, inlines the exact text as the payload's source/xml, and records the reference with the bytes' SHA-256 in
/// payload.inputReference. The worker then hashes the inlined text into the preview exactly like inline input, so a later change to
/// the referenced file cannot alter a prepared change. A reference is a string (an upload: reference or a path) or
/// {path, sha256, bytes?}, the shape artifact results report; the object form is refused unless the file still has that hash.
/// hmi_classic_screen_edit resolves xmlRef in each additionalScreens member as well.</summary>
public static class ChangeInputReference
{
    /// <summary>The worker's inline limit for source and XML text.</summary>
    public const int MaxBytes = 2 * 1024 * 1024;

    private static readonly Dictionary<string, (string Reference, string Inline)> Kinds = new(StringComparer.Ordinal)
    {
        ["source_upsert"] = ("sourceRef", "source"),
        ["block_import_xml"] = ("xmlRef", "xml"),
        // Classic HMI imports carry one complete native export document in payload.xml.
        ["hmi_classic_import"] = ("xmlRef", "xml"),
        ["hmi_classic_screen_edit"] = ("xmlRef", "xml"),
    };

    /// <summary>Returns the payload unchanged unless it names a reference for its kind; a reference for another kind is refused.</summary>
    /// <remarks>A source_upsert or block_import_xml batch resolves each item's sourceRef or xmlRef the same way, recording
    /// inputReference in that item; the whole request stays bounded by <see cref="BridgeProtocol.MaxRequestBytes"/>
    /// (RequestTooLarge), so split larger batches.</remarks>
    public static JsonElement Resolve(string kind, JsonElement payload, string artifactsRoot, Func<string, (string Path, string FileName, string Sha256)> resolveUpload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return payload;
        var args = JsonNode.Parse(payload.GetRawText())!.AsObject();
        bool changed = false;
        if (kind is "source_upsert" or "block_import_xml" && args["items"] is JsonArray items)
            for (int index = 0; index < items.Count; index++)
                if (items[index] is JsonObject item)
                    try { changed |= ResolveObject(kind, item, artifactsRoot, resolveUpload); }
                    catch (BridgeException error) { throw new BridgeException(error.Code, $"items[{index}]: {error.Message}"); }
        if (kind == "hmi_classic_screen_edit" && args["additionalScreens"] is JsonArray screens)
            for (int index = 0; index < screens.Count; index++)
                if (screens[index] is JsonObject screen)
                    // A screen member holds exactly target and xml, so its provenance is the xml text the preview hashes.
                    try { changed |= ResolveObject(kind, screen, artifactsRoot, resolveUpload, record: false); }
                    catch (BridgeException error) { throw new BridgeException(error.Code, $"additionalScreens[{index}]: {error.Message}"); }
        changed |= ResolveObject(kind, args, artifactsRoot, resolveUpload);
        return changed ? JsonSerializer.SerializeToElement(args, BridgeProtocol.Json) : payload;
    }

    private static bool ResolveObject(string kind, JsonObject args, string artifactsRoot, Func<string, (string Path, string FileName, string Sha256)> resolveUpload, bool record = true)
    {
        var supplied = Kinds.Values.Where(k => args.ContainsKey(k.Reference)).ToArray();
        if (supplied.Length == 0) return false;
        if (!Kinds.TryGetValue(kind, out var names) || supplied.Any(k => k.Reference != names.Reference))
            throw new BridgeException("InvalidRequest", "sourceRef is accepted only by source_upsert, and xmlRef only by block_import_xml, hmi_classic_import and hmi_classic_screen_edit.");
        if (args.ContainsKey(names.Inline) || args.ContainsKey("xmlArtifact")) throw new BridgeException("InvalidRequest", $"Use {names.Inline}, xmlArtifact or {names.Reference}, only one of them.");
        if (args.ContainsKey("inputReference")) throw new BridgeException("InvalidRequest", "inputReference is recorded by the Host and cannot be supplied.");
        var (reference, expectedSha256, expectedBytes) = Reference(args[names.Reference], names.Reference);
        var (bytes, origin) = Read(reference, artifactsRoot, resolveUpload);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (expectedSha256 != null && (!string.Equals(sha256, expectedSha256, StringComparison.OrdinalIgnoreCase) || (expectedBytes != null && expectedBytes != bytes.Length)))
            throw new BridgeException("ArtifactChanged", $"The file {names.Reference} names no longer has the given sha256 or bytes; read it again.");
        args.Remove(names.Reference);
        args[names.Inline] = Decode(bytes, names.Reference);
        if (!record) return true;
        args["inputReference"] = new JsonObject
        {
            ["field"] = names.Inline,
            ["reference"] = reference,
            ["origin"] = origin,
            ["bytes"] = bytes.Length,
            ["sha256"] = sha256,
        };
        return true;
    }

    private static (string Reference, string? Sha256, long? Bytes) Reference(JsonNode? node, string field)
    {
        if (node is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text)) return (text, null, null);
        if (node is JsonObject shape && shape.All(p => p.Key is "path" or "sha256" or "bytes")
            && shape["path"] is JsonValue pathValue && pathValue.TryGetValue(out string? path) && !string.IsNullOrWhiteSpace(path)
            && shape["sha256"] is JsonValue hashValue && hashValue.TryGetValue(out string? hash) && hash.Length == 64 && hash.All(Uri.IsHexDigit))
        {
            if (!shape.ContainsKey("bytes")) return (path, hash, null);
            if (shape["bytes"] is JsonValue byteValue && byteValue.TryGetValue(out long bytes)) return (path, hash, bytes);
        }
        throw new BridgeException("InvalidRequest", field + " must be a non-empty string or {path, sha256, bytes?} with a 64-digit hex sha256.");
    }

    private static (byte[] Bytes, string Origin) Read(string reference, string artifactsRoot, Func<string, (string Path, string FileName, string Sha256)> resolveUpload)
    {
        if (reference.StartsWith("upload:", StringComparison.Ordinal))
        {
            var upload = resolveUpload(reference);
            byte[] data = ReadBounded(upload.Path);
            // The upload store verified this hash at commit; a mismatch now means the stored bytes changed.
            if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(data)), upload.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new BridgeException("ArtifactChanged", "The committed upload no longer matches its SHA-256.");
            return (data, "upload");
        }
        // ArtifactStore enforces the artifact-directory boundary and refuses links and junctions.
        var probe = new ArtifactStore(artifactsRoot).Read(reference, 0, 1);
        string full = Path.Combine(Path.GetFullPath(artifactsRoot), probe.RelativePath);
        byte[] bytes = ReadBounded(full);
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), probe.Sha256, StringComparison.Ordinal))
            throw new BridgeException("ArtifactChanged", "The referenced file changed while it was read.");
        return (bytes, "artifactDirectory");
    }

    private static byte[] ReadBounded(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new BridgeException("ArtifactUnavailable", "The referenced file does not exist.");
        if (info.Length > MaxBytes) throw new BridgeException("InputTooLarge", $"Referenced input exceeds {MaxBytes / (1024 * 1024)} MiB.");
        return File.ReadAllBytes(path);
    }

    private static string Decode(byte[] bytes, string field)
    {
        var span = bytes.AsSpan();
        if (span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) span = span[3..];
        try { return new UTF8Encoding(false, true).GetString(span); }
        catch (DecoderFallbackException) { throw new BridgeException("InvalidRequest", field + " must reference UTF-8 text."); }
    }
}
