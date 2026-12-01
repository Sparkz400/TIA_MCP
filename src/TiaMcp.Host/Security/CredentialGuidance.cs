using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core;
using TiaMcp.Core.Security;

namespace TiaMcp.Host;

/// <summary>
/// Turns a credential refusal that names the public binding to store into steps the user can follow without ever giving the
/// password to the assistant: the binding file, the exact local CLI command of this Host and the tool call that takes the
/// resulting reference (docs/reference/protected-credentials.md#credential-guidance). A user once typed a UMAC password into
/// the chat because a refusal said only that the project was protected.
/// </summary>
internal static class CredentialGuidance
{
    internal const string NeverInChat = "Never type or paste the password into the chat, a tool argument or a file. Only the user enters it, at the hidden prompt of the local command; tools take only the reference it prints.";
    private static readonly string[] Codes = ["UmacCredentialRequired", "SafetyLoginRequired", "CredentialContextMismatch", "CredentialUnavailable", "CredentialRetired"];

    /// <summary>The refusal with credentialGuidance (and the binding hash) added when it names a binding or a UMAC route; otherwise unchanged.</summary>
    internal static BridgeException Enrich(BridgeOperationException error)
    {
        if (!Codes.Contains(error.Code, StringComparer.Ordinal) || error.Details is not { ValueKind: JsonValueKind.Object } raw) return error;
        var details = JsonNode.Parse(raw.GetRawText())!.AsObject();
        if (details["credentialGuidance"] is not null || details["expectedBinding"] is null && details["bindingTemplate"] is null) return error;
        Add(error.Code, details);
        return new BridgeOperationException(error.Code, error.Message, JsonSerializer.SerializeToElement(details, BridgeProtocol.Json));
    }

    /// <summary>Adds credentialGuidance to refusal details that carry expectedBinding or bindingTemplate, and umacRoute for a UMAC login.</summary>
    internal static void Add(string code, JsonObject details)
    {
        var route = details["umacRoute"] as JsonObject;
        string? tool = route?["tool"]?.GetValue<string>();
        string boundPath = route?["boundPath"]?.GetValue<string>() ?? "";
        string command = Command(route?["vaultName"]?.GetValue<string>());
        var steps = new JsonArray();
        if (details["expectedBinding"] is JsonObject binding)
        {
            try { details["expectedBindingSha256"] ??= ProtectedCredentialGuard.BindingHash(binding.Deserialize<CredentialBinding>(CredentialVault.Json)!); }
            catch (Exception error) when (error is JsonException or BridgeException) { }
            steps.Add("Save expectedBinding exactly as it is, as UTF-8 JSON, to a file such as binding.json on this computer.");
            steps.Add("The user runs in a local PowerShell console on this computer, not in the chat: " + command + ". It asks for the password without echoing it and prints JSON whose reference field is the protected credential reference.");
            steps.Add(NextStep(code, tool));
        }
        else
        {
            steps.Add("Ask the user only for the UMAC user name and whether it is a project or global (UMC) user, never for the password.");
            steps.Add("Call " + (tool ?? "the tool") + " again with the same arguments plus umacUserName and umacUserType and without umacCredential: nothing is opened or retrieved, and the refusal carries the exact expectedBinding.");
            steps.Add("Store the password under that binding with " + command + " and call " + (tool ?? "the tool") + " again with umacCredential set to the printed reference.");
        }
        var guidance = new JsonObject
        {
            ["neverInChat"] = NeverInChat,
            ["steps"] = steps,
            ["command"] = command,
            ["docs"] = "docs/reference/protected-credentials.md#credential-guidance",
        };
        if (route is not null)
            guidance["binds"] = tool switch
            {
                "project_retrieve" => "The credential is bound to the exact archive file " + boundPath + ", the UMAC user and the user type.",
                "project_copy" => "The credential is bound to the exact path of the project being copied (" + boundPath + "), the UMAC user and the user type: the same credential project_open used for it.",
                _ => "The credential is bound to the exact project path " + boundPath + ", the UMAC user and the user type.",
            };
        details["credentialGuidance"] = guidance;
    }

    private static string NextStep(string code, string? tool)
    {
        string call = tool is null ? "Pass the printed reference object in place of the old one" : "Call " + tool + " again with the same arguments, umacUserName, umacUserType and umacCredential set to the printed reference object";
        return code switch
        {
            "CredentialContextMismatch" => "The given reference belongs to another binding (path, user or type). " + call + ".",
            "CredentialUnavailable" => "The given reference cannot be read in this credential store (another vault name, Windows user or execution context, or the record is gone). " + call + ".",
            "CredentialRetired" => "The given reference was retired. " + call + ".",
            "SafetyLoginRequired" => "Call change_prepare again with the same kind and payload plus safetyCredential set to the printed reference object (or log on to the safety program in TIA yourself and prepare again).",
            _ => call + ".",
        };
    }

    // This Host's own executable when it runs as TiaMcp.Host, so the command works as written in the user's console.
    internal static string Command(string? vaultName = null)
    {
        string? path = Environment.ProcessPath;
        string exe = path is not null && string.Equals(Path.GetFileNameWithoutExtension(path), "TiaMcp.Host", StringComparison.OrdinalIgnoreCase) ? "& \"" + path + "\"" : "TiaMcp.Host.exe";
        return exe + " --credential-store create --binding binding.json" + (vaultName is null or "default" ? "" : " --vault-name " + vaultName);
    }
}
