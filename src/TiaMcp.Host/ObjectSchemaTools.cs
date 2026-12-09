using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;

namespace TiaMcp.Host;

// #364: generic Openness metadata of any object object_resolve reaches. Metadata is the attribute, composition, service, invocation
// and creation infos; a value is read only for an attribute named in valuesFor. Nothing is invoked, written or created.
public sealed partial class TiaTools
{
    internal const int SchemaMaxRows = 2000, SchemaMaxValueNames = 64, SchemaMaxChildSteps = 8;
    private const string ChildPathDescription = "Optional steps below the resolved object: [{composition, index} or {composition, name}], at most 8; composition as object_schema lists it.";

    [McpServerTool(Name = "object_schema", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Escape hatch for objects without a typed tool: the Openness metadata of any object object_resolve selects (selectors as there), optionally below it via childPath. Sections: attributes (name, access, supported types, enum names), compositions, services (type names), invocations (name, return and parameter types) and, with includeCreation, creation infos. Values only for valuesFor names with includeValues; secrets never. Paged by maxRows/pageCursor, truncation explicit. Never invokes, writes, creates or requests a service.")]
    public Task<CallToolResult> ObjectSchema(JsonElement selectors, CancellationToken cancellationToken,
        [Description(ChildPathDescription)] JsonElement? childPath = null,
        bool includeAttributes = true, bool includeCompositions = true, bool includeServices = true, bool includeInvocations = true, bool includeCreation = false,
        [Description("Count each listed composition's elements (GetComposition, up to 10000).")] bool includeCompositionCounts = false,
        bool includeValues = false, [Description("Attribute names whose values to read (1..64); requires includeValues. Sensitive names are excluded.")] string[]? valuesFor = null,
        [Description("Rows per page, 1..2000.")] int maxRows = 500, [Description("paging.pageCursor of the previous page of the same request.")] string? pageCursor = null)
    {
        var arguments = SchemaArguments(selectors, childPath, maxRows, pageCursor, includeValues, valuesFor);
        if (arguments.Error is { } refused) return Task.FromResult(refused);
        var args = arguments.Arguments!;
        args["includeAttributes"] = includeAttributes; args["includeCompositions"] = includeCompositions; args["includeServices"] = includeServices;
        args["includeInvocations"] = includeInvocations; args["includeCreation"] = includeCreation; args["includeCompositionCounts"] = includeCompositionCounts;
        return Call("object_schema", args, cancellationToken);
    }

    [McpServerTool(Name = "object_service_probe", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("The object_schema of one service of an object: serviceType must be a full name the object's own GetServiceInfos reports (object_schema services) and on the read-only allowlist (containers such as SoftwareContainer, DriveObjectContainer, NetworkInterface); else ServiceNotReported or ServiceNotAllowlisted. Calls GetService<T>() once, then reads metadata as object_schema does; serviceChildPath walks compositions of the service object. Never invokes, writes or creates.")]
    public Task<CallToolResult> ObjectServiceProbe(JsonElement selectors, string serviceType, CancellationToken cancellationToken,
        [Description(ChildPathDescription)] JsonElement? childPath = null, [Description("Steps below the service object, as childPath.")] JsonElement? serviceChildPath = null,
        bool includeAttributes = true, bool includeCompositions = true, bool includeServices = true, bool includeInvocations = true, bool includeCreation = false,
        bool includeCompositionCounts = false, bool includeValues = false, string[]? valuesFor = null, int maxRows = 500, string? pageCursor = null)
    {
        if (string.IsNullOrWhiteSpace(serviceType) || serviceType.Length > 512 || serviceType.Any(char.IsWhiteSpace))
            return Task.FromResult(ToolResult.Error("InvalidRequest", "serviceType must be one full type name from object_schema services."));
        var arguments = SchemaArguments(selectors, childPath, maxRows, pageCursor, includeValues, valuesFor);
        if (arguments.Error is { } refused) return Task.FromResult(refused);
        if (StepError(serviceChildPath, "serviceChildPath") is { } stepError) return Task.FromResult(stepError);
        var args = arguments.Arguments!;
        args["serviceType"] = serviceType;
        if (serviceChildPath is { ValueKind: JsonValueKind.Array } below) args["serviceChildPath"] = JsonNode.Parse(below.GetRawText());
        args["includeAttributes"] = includeAttributes; args["includeCompositions"] = includeCompositions; args["includeServices"] = includeServices;
        args["includeInvocations"] = includeInvocations; args["includeCreation"] = includeCreation; args["includeCompositionCounts"] = includeCompositionCounts;
        return Call("object_service_probe", args, cancellationToken);
    }

    [McpServerTool(Name = "valid_types", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("The exact type names the API reports for an object (selectors and childPath as object_schema): context service (GetServiceInfos), creation (GetCreationInfos of compositionName, plus exported public subtypes unless includeSubtypes is false) or generic (public types of the Siemens.Engineering assemblies that satisfy the constraints of genericParameter of the generic method methodName, e.g. GetService). Use these strings instead of guessing type names. Paged by maxRows/offset. Never invokes or creates.")]
    public Task<CallToolResult> ValidTypes(JsonElement selectors, string context, CancellationToken cancellationToken,
        [Description(ChildPathDescription)] JsonElement? childPath = null, string? compositionName = null, bool includeSubtypes = true,
        string? methodName = null, int genericParameter = 0, [Description("Exact signature when several generic methods share methodName.")] string? methodSignature = null,
        [Description("Rows per page, 1..2000.")] int maxRows = 500, int offset = 0)
    {
        if (context is not ("service" or "creation" or "generic")) return Task.FromResult(ToolResult.Error("InvalidRequest", "context must be service, creation or generic."));
        if (context == "creation" && string.IsNullOrWhiteSpace(compositionName)) return Task.FromResult(ToolResult.Error("InvalidRequest", "context creation requires compositionName."));
        if (context == "generic" && string.IsNullOrWhiteSpace(methodName)) return Task.FromResult(ToolResult.Error("InvalidRequest", "context generic requires methodName."));
        if (genericParameter < 0 || offset < 0) return Task.FromResult(ToolResult.Error("InvalidRequest", "genericParameter and offset must not be negative."));
        var arguments = SchemaArguments(selectors, childPath, maxRows, null, false, null);
        if (arguments.Error is { } refused) return Task.FromResult(refused);
        var args = arguments.Arguments!;
        args["context"] = context; args["compositionName"] = compositionName; args["includeSubtypes"] = includeSubtypes; args["methodName"] = methodName;
        args["genericParameter"] = genericParameter; args["methodSignature"] = methodSignature; args["offset"] = offset;
        return Call("valid_types", args, cancellationToken);
    }

    /// <summary>Shared Host-side checks before anything reaches the worker: selectors object, childPath shape, maxRows, cursor and valuesFor.</summary>
    internal static (JsonObject? Arguments, CallToolResult? Error) SchemaArguments(JsonElement selectors, JsonElement? childPath, int maxRows, string? pageCursor, bool includeValues, string[]? valuesFor)
    {
        if (selectors.ValueKind != JsonValueKind.Object) return (null, ToolResult.Error("InvalidRequest", "selectors must be an object as for object_resolve."));
        var args = JsonNode.Parse(selectors.GetRawText())!.AsObject();
        foreach (string reserved in new[] { "childPath", "serviceChildPath", "valuesFor", "includeValues", "maxRows", "pageCursor", "serviceType", "context", "offset" })
            if (args.ContainsKey(reserved)) return (null, ToolResult.Error("InvalidRequest", reserved + " is a tool argument, not a selector."));
        if (maxRows is < 1 or > SchemaMaxRows) return (null, ToolResult.Error("InvalidRequest", "maxRows must be between 1 and " + SchemaMaxRows + "."));
        if (pageCursor is not null && !CursorShape().IsMatch(pageCursor)) return (null, ToolResult.Error("InvalidCursor", "pageCursor is not a cursor object_schema issued."));
        if (includeValues != (valuesFor is not null))
            return (null, ToolResult.Error("InvalidRequest", includeValues ? "includeValues requires valuesFor: the attribute names to read." : "valuesFor requires includeValues: true."));
        if (valuesFor is not null && (valuesFor.Length is 0 or > SchemaMaxValueNames || valuesFor.Any(string.IsNullOrWhiteSpace) || valuesFor.Distinct(StringComparer.Ordinal).Count() != valuesFor.Length))
            return (null, ToolResult.Error("InvalidRequest", "valuesFor must list 1.." + SchemaMaxValueNames + " distinct attribute names."));
        if (StepError(childPath, "childPath") is { } stepError) return (null, stepError);
        if (childPath is { ValueKind: JsonValueKind.Array } steps) args["childPath"] = JsonNode.Parse(steps.GetRawText());
        args["maxRows"] = maxRows; args["pageCursor"] = pageCursor; args["includeValues"] = includeValues;
        if (valuesFor is not null) args["valuesFor"] = new JsonArray(valuesFor.Select(name => (JsonNode?)name).ToArray());
        return (args, null);
    }

    private static CallToolResult? StepError(JsonElement? path, string name)
    {
        if (path is null || path.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (path.Value.ValueKind != JsonValueKind.Array || path.Value.GetArrayLength() > SchemaMaxChildSteps)
            return ToolResult.Error("InvalidRequest", name + " must be an array of at most " + SchemaMaxChildSteps + " {composition, index | name} steps.");
        foreach (var step in path.Value.EnumerateArray())
            if (step.ValueKind != JsonValueKind.Object || !step.TryGetProperty("composition", out var composition) || composition.ValueKind != JsonValueKind.String
                || step.TryGetProperty("index", out _) == step.TryGetProperty("name", out _))
                return ToolResult.Error("InvalidRequest", "Each " + name + " step is {composition, index} or {composition, name}.");
        return null;
    }

    [GeneratedRegex(@"^os1\.[0-9]{1,9}\.[0-9a-f]{16}$", RegexOptions.CultureInvariant)]
    private static partial Regex CursorShape();
}
