using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core;
using TiaMcp.Core.Security;
using TiaMcp.Security;

namespace TiaMcp.Host;

internal sealed record CredentialRouteSlot(string Slot, string VaultName, CredentialReference Reference, CredentialBinding Binding);

/// <summary>
/// Hands credential-store secrets to exactly one admitted worker change apply or UMAC retrieve/copy, or to one project_open
/// with a UMAC login. It sits between the admission dispatcher and the worker: for an admitted mutation the worker names the
/// public slots in its mutation_begin reply, the Host validates and seals them before admission, and only mutation_dispatch
/// for that lease carries the sealed envelopes; for project_open the Host seals the login to a fresh nonce, the path and the
/// user (SealProjectLogin). No secret enters tool arguments. Refusals that name a binding gain credentialGuidance.
/// </summary>
internal sealed class CredentialRoute(IBridgeClient inner, Func<string, CredentialVault>? vaults = null) : IBridgeClient
{
    // Purposes a worker may request: block know-how/write passwords, the CPU protection level's full-access password and the safety
    // program password, which an F-block change uses only to log on to the safety offline program (never to set or revoke it).
    private static readonly string[] Purposes = ["blockProtection", "cpuProtection", "safetyProgram"];
    private readonly Func<string, CredentialVault> open = vaults ?? (name => CredentialVault.Existing(CredentialVault.UserRoot(name)));
    private string? lease;
    private List<(string Slot, byte[] Envelope)>? envelopes;

    public async Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
    {
        // A refusal that names the binding to store (Host or worker) gains the steps and the exact local CLI command.
        try { return await Route(operation, arguments, cancellationToken); }
        catch (BridgeOperationException error) when (CredentialGuidance.Enrich(error) is var enriched && !ReferenceEquals(enriched, error)) { throw enriched; }
    }

    private async Task<JsonElement> Route(string operation, object? arguments, CancellationToken cancellationToken)
    {
        if (operation == "project_open")
        {
            var request = SealProjectLogin(arguments, out byte[]? envelope);
            try { return await inner.CallAsync(operation, request, cancellationToken); }
            finally { if (envelope is not null) CryptographicOperations.ZeroMemory(envelope); }
        }
        if (operation == "mutation_begin")
        {
            Clear();
            var begin = await inner.CallAsync(operation, arguments, cancellationToken);
            var request = JsonSerializer.SerializeToNode(arguments, BridgeProtocol.Json)!.AsObject();
            bool requested = begin.TryGetProperty("credentials", out var slots) && slots.ValueKind != JsonValueKind.Null;
            // A UMAC retrieve or copy that names a reference never dispatches unsealed, even against a worker that names no slot.
            if (!requested && !AdmittedLogin(request)) return begin;
            // mutation_end needs the exact token; a reply without one names no lease the Host could end (tia_detach releases it).
            string token = begin.TryGetProperty("leaseToken", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw Invalid();
            try { envelopes = requested ? Seal(request, slots, token) : throw Invalid(); lease = token; return begin; }
            catch
            {
                // A refused credential never reaches admission; release the native lease the dispatcher has not seen yet.
                // The refusal is rethrown either way; stderr names a failed release (code only, never the token).
                try { await inner.CallAsync("mutation_end", new { leaseToken = token }, CancellationToken.None); }
                catch (Exception e) { Console.Error.WriteLine($"credential route: mutation_end after a refused credential failed: {(e is BridgeException b ? b.Code : e.GetType().FullName)}"); }
                throw;
            }
        }
        if (operation == "mutation_dispatch" && envelopes is not null)
        {
            var request = JsonSerializer.SerializeToNode(arguments, BridgeProtocol.Json)!.AsObject();
            try
            {
                if (request["leaseToken"]?.GetValue<string>() != lease) throw Invalid();
                request["credentials"] = new JsonArray(envelopes.Select(e => (JsonNode)new JsonObject { ["slot"] = e.Slot, ["envelope"] = Convert.ToBase64String(e.Envelope) }).ToArray());
                return await inner.CallAsync(operation, request, cancellationToken);
            }
            finally { Clear(); }
        }
        if (operation == "mutation_end") Clear();
        return await inner.CallAsync(operation, arguments, cancellationToken);
    }

    private static readonly string[] LoginOperations = ["project_retrieve", "project_copy"];

    private static bool AdmittedLogin(JsonObject begin) => begin["operation"] is JsonValue op && op.TryGetValue<string>(out var name) && LoginOperations.Contains(name, StringComparer.Ordinal) &&
        begin["arguments"]?["umac"]?["reference"] is JsonObject;

    private List<(string, byte[])> Seal(JsonObject begin, JsonElement requested, string token)
    {
        if (begin["operation"] is JsonValue op && op.TryGetValue<string>(out var name) && LoginOperations.Contains(name, StringComparer.Ordinal))
            return [SealAdmittedLogin(name, begin["arguments"] as JsonObject ?? throw Invalid(), requested, token)];
        if (begin["operation"]?.GetValue<string>() != "change_apply" || begin["arguments"] is not JsonObject apply ||
            requested.ValueKind != JsonValueKind.Array || requested.GetArrayLength() is < 1 or > 4) throw Invalid();
        string changeId = Text(apply["changeId"]), previewHash = Text(apply["previewHash"]);
        CredentialRouteSlot[] slots;
        try { slots = requested.EnumerateArray().Select(row => row.Deserialize<CredentialRouteSlot>(CredentialVault.Json) ?? throw Invalid()).ToArray(); }
        catch (JsonException) { throw Invalid(); }
        if (slots.Select(s => s.Slot).Distinct(StringComparer.Ordinal).Count() != slots.Length || slots.Any(s => s.Slot is null || s.Slot.Length is < 1 or > 32 || !s.Slot.All(char.IsAsciiLetter)) ||
            slots.Select(s => s.VaultName).Distinct(StringComparer.Ordinal).Count() != 1 || slots.Select(s => s.Reference?.VaultId).Distinct(StringComparer.Ordinal).Count() != 1)
            throw Invalid();
        foreach (var slot in slots)
        {
            ProtectedCredentialGuard.ValidateReference(slot.Reference); ProtectedCredentialGuard.ValidateBinding(slot.Binding);
            // A routed binding always names a V21 resource of its own purpose, so a credential of one purpose never serves another.
            if (!Purposes.Contains(slot.Binding.Purpose, StringComparer.Ordinal) || slot.Binding.Resource.Provider != "siemensTiaPortalV21" ||
                slot.Binding.Resource.ResourceKind != slot.Binding.Purpose) throw Invalid();
            string expected = ProtectedCredentialGuard.BindingHash(slot.Binding);
            // The public binding the worker derived from the exact target goes back to the caller, so a matching credential can be created.
            if (slot.Reference.BindingSha256 != expected)
                throw new BridgeOperationException("CredentialContextMismatch", "The credential reference is not bound to this exact target and purpose. Create a credential with the expected binding; no secret was read.",
                    JsonSerializer.SerializeToElement(new { slot = slot.Slot, expectedBinding = slot.Binding, expectedBindingSha256 = expected }, BridgeProtocol.Json));
        }
        var sealedSlots = new List<(string, byte[])>();
        try
        {
            foreach (var slot in slots)
            {
                byte[]? envelope = null; bool password = true;
                try
                {
                    open(slot.VaultName).Use(slot.Reference, slot.Binding, secret =>
                    {
                        if (password = CredentialRouteEnvelope.IsPassword(secret))
                            envelope = CredentialRouteEnvelope.Seal(secret, CredentialRouteEnvelope.Entropy(token, changeId, previewHash, slot.Slot, slot.Reference.CredentialId, slot.Reference.BindingSha256));
                    });
                }
                // A missing or unreadable record surfaces as a file-system error before any decryption. The refusal names the
                // binding, so the user can store a usable credential (CredentialGuidance).
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw SlotRefused("CredentialUnavailable", slot); }
                catch (BridgeException error) when (error is not BridgeOperationException && error.Code is "CredentialUnavailable" or "CredentialRetired") { throw SlotRefused(error.Code, slot); }
                if (!password) throw ProtectedCredentialGuard.Error("CredentialFormatInvalid");
                sealedSlots.Add((slot.Slot, envelope ?? throw SlotRefused("CredentialUnavailable", slot)));
            }
            return sealedSlots;
        }
        catch { foreach (var (_, bytes) in sealedSlots) CryptographicOperations.ZeroMemory(bytes); throw; }
    }

    // project_open of a UMAC-protected project: the tool argument names a public reference, user and type. The Host derives the
    // binding from the exact full project path, checks the reference against it, and seals the password to a fresh nonce,
    // that path and user, so the worker receives only an envelope for this one open (docs/reference/protected-credentials.md).
    private object? SealProjectLogin(object? arguments, out byte[]? envelope)
    {
        envelope = null;
        if (JsonSerializer.SerializeToNode(arguments, BridgeProtocol.Json) is not JsonObject request || request["umac"] is not JsonObject umac) return arguments;
        string path;
        try { path = Path.GetFullPath(Text(request["path"], 32767)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { throw new BridgeException("InvalidRequest", "project_open needs an absolute .ap21 path for a UMAC login."); }
        var (user, type, vaultName, given) = Login(umac);
        // A user without a reference asks for the exact binding: refused before any secret is read or the worker is called.
        var reference = given ?? throw new BridgeOperationException("UmacCredentialRequired", "No umacCredential was given for " + user +
            ". Store the password under expectedBinding with the local credential CLI and call project_open again with the reference; nothing was opened.",
            LoginDetails("project_open", path, user, type, vaultName));
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        envelope = SealLogin("project_open", path, user, type, vaultName, reference,
            r => CredentialRouteEnvelope.ProjectOpenEntropy(nonce, path, user, type, r.CredentialId, r.BindingSha256));
        request["umac"] = new JsonObject
        {
            ["userName"] = user,
            ["userType"] = type,
            ["credentialId"] = reference.CredentialId,
            ["bindingSha256"] = reference.BindingSha256,
            ["nonce"] = nonce,
            ["envelope"] = Convert.ToBase64String(envelope)
        };
        return request;
    }

    // project_retrieve and project_copy with a UMAC login are admitted mutations: the worker names one umacPassword slot bound
    // to the exact source it resolved (the .zap21 archive, or the copied project's .ap21), and the Host seals the password to
    // the lease, so only that lease's dispatch carries it (docs/reference/protected-credentials.md#retrieve-and-copy-umac-route).
    private (string, byte[]) SealAdmittedLogin(string operation, JsonObject arguments, JsonElement requested, string token)
    {
        if (arguments["umac"] is not JsonObject umac || requested.ValueKind != JsonValueKind.Array || requested.GetArrayLength() != 1) throw Invalid();
        CredentialRouteSlot slot;
        try { slot = requested[0].Deserialize<CredentialRouteSlot>(CredentialVault.Json) ?? throw Invalid(); }
        catch (JsonException) { throw Invalid(); }
        var (user, type, vaultName, reference) = Login(umac);
        if (reference is null || slot.Binding?.Resource is null) throw Invalid();
        ProtectedCredentialGuard.ValidateBinding(slot.Binding);
        string path = slot.Binding.Resource.Authority;
        // The slot must be this login's own reference and binding; a retrieve's source is the archive argument itself.
        if (slot.Slot != "umacPassword" || slot.VaultName != vaultName || slot.Reference != reference ||
            ProtectedCredentialGuard.BindingHash(slot.Binding) != ProtectedCredentialGuard.BindingHash(ProjectLoginBinding(path, user, type)) ||
            operation == "project_retrieve" && path != FullPath(arguments["archivePath"]))
            throw Invalid();
        return ("umacPassword", SealLogin(operation, path, user, type, vaultName, reference,
            r => CredentialRouteEnvelope.AdmittedUmacEntropy(token, operation, path, user, type, r.CredentialId, r.BindingSha256)));
    }

    private static (string User, string Type, string VaultName, CredentialReference? Reference) Login(JsonObject umac)
    {
        string user = Text(umac["userName"], 256), type = Text(umac["userType"], 16), vaultName = umac["vaultName"] is null ? "default" : Text(umac["vaultName"], 32);
        if (user.Any(char.IsControl) || type is not ("project" or "global")) throw ProtectedCredentialGuard.Error("CredentialInputInvalid");
        if (umac["reference"] is null) return (user, type, vaultName, null);
        CredentialReference reference;
        try { reference = umac["reference"].Deserialize<CredentialReference>(CredentialVault.Json) ?? throw ProtectedCredentialGuard.Error("CredentialInputInvalid"); }
        catch (JsonException) { throw ProtectedCredentialGuard.Error("CredentialInputInvalid"); }
        ProtectedCredentialGuard.ValidateReference(reference);
        return (user, type, vaultName, reference);
    }

    // Checks one UMAC login reference against the binding of its exact source and seals the password under the given entropy.
    // Every refusal names the binding to store, so the Host can say how to create a usable credential (CredentialGuidance).
    private byte[] SealLogin(string tool, string path, string user, string type, string vaultName, CredentialReference reference, Func<CredentialReference, byte[]> entropy)
    {
        var binding = ProjectLoginBinding(path, user, type);
        if (reference.BindingSha256 != ProtectedCredentialGuard.BindingHash(binding))
            throw new BridgeOperationException("CredentialContextMismatch", "The credential reference is not bound to this exact path, UMAC user and user type. Create a credential with the expected binding; no secret was read.",
                LoginDetails(tool, path, user, type, vaultName));
        byte[]? sealedLogin = null; bool password = true;
        try
        {
            open(vaultName).Use(reference, binding, secret =>
            {
                if (password = CredentialRouteEnvelope.IsPassword(secret)) sealedLogin = CredentialRouteEnvelope.Seal(secret, entropy(reference));
            });
        }
        // A missing or unreadable record surfaces as a file-system error before any decryption.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw Refused("CredentialUnavailable", tool, path, user, type, vaultName); }
        catch (BridgeException error) when (error is not BridgeOperationException && error.Code is "CredentialUnavailable" or "CredentialRetired") { throw Refused(error.Code, tool, path, user, type, vaultName); }
        if (!password) throw ProtectedCredentialGuard.Error("CredentialFormatInvalid");
        return sealedLogin ?? throw Refused("CredentialUnavailable", tool, path, user, type, vaultName);
    }

    private static BridgeOperationException SlotRefused(string code, CredentialRouteSlot slot) =>
        new(code, ProtectedCredentialGuard.Error(code).Message + " credentialGuidance names how the user stores a usable credential.",
            JsonSerializer.SerializeToElement(new { slot = slot.Slot, expectedBinding = slot.Binding, expectedBindingSha256 = ProtectedCredentialGuard.BindingHash(slot.Binding) }, BridgeProtocol.Json));

    private static BridgeOperationException Refused(string code, string tool, string path, string user, string type, string vaultName) =>
        new(code, ProtectedCredentialGuard.Error(code).Message + " credentialGuidance names how the user stores a usable credential.", LoginDetails(tool, path, user, type, vaultName));

    // The public binding of a UMAC login and the route it belongs to; CredentialGuidance turns them into steps.
    private static JsonElement LoginDetails(string tool, string path, string user, string type, string vaultName)
    {
        var binding = ProjectLoginBinding(path, user, type);
        return JsonSerializer.SerializeToElement(new
        {
            expectedBinding = binding,
            expectedBindingSha256 = ProtectedCredentialGuard.BindingHash(binding),
            umacRoute = new { tool, boundPath = path, userName = user, userType = type, vaultName = vaultName == "default" ? null : vaultName },
        }, BridgeProtocol.Json);
    }

    private static string FullPath(JsonNode? node)
    {
        try { return Path.GetFullPath(Text(node, 32767)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { throw Invalid(); }
    }

    /// <summary>The binding a UMAC project login credential is created with; the V21 worker derives the same (RoutedCredentials.UmacBinding).</summary>
    internal static CredentialBinding ProjectLoginBinding(string projectPath, string userName, string userType) =>
        new(new("siemensTiaPortalV21", projectPath, projectPath, "projectUmac", userName), "projectUmac", userType == "global" ? "globalUser" : "projectUser");

    private static string Text(JsonNode? node, int max) => node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 && text.Length <= max ? text
        : throw ProtectedCredentialGuard.Error("CredentialInputInvalid");

    private void Clear()
    {
        foreach (var (_, bytes) in envelopes ?? []) CryptographicOperations.ZeroMemory(bytes);
        envelopes = null; lease = null;
    }

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length is > 0 and <= 128 ? text : throw Invalid();
    private static BridgeException Invalid() => new("CredentialRouteInvalid", "The worker's credential request does not name exact public slots for one admitted change apply, retrieve or copy; no secret was read.");
}
