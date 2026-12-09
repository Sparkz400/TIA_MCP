using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Core;
using TiaMcp.Core.Engineering;

namespace TiaMcp.Host;

/// <summary>routine_run and routine_status: the MCP wrappers of the routine executor that the --routine verb runs. Both entry points
/// call the same RoutineExecutor through the same Host change tools, so the summary is the same.</summary>
[McpServerToolType]
public sealed class RoutineTools(IBridgeClient bridge, HostOptions options)
{
    // One routine at a time per Host: its steps must not interleave with another routine's in the one engineering session.
    private static readonly SemaphoreSlim Running = new(1, 1);

    [McpServerTool(Name = "routine_run", Destructive = true, OpenWorld = false)]
    [Description("Run a routine (contracts/routine.v1.schema.json): ordered change steps of existing kinds, each through change_prepare and change_apply (checkpoint, save=false, key runId/stepId), in this session's project, then one project_save if no required step failed (owned instance only; noSave or save:never skip it). continueOnFailure per step or routine default. No retry, restore or command step. Journal under routines/<runId>; dryRun only prepares.")]
    public async Task<CallToolResult> Run(JsonElement routine, CancellationToken cancellationToken, bool dryRun = false, bool noSave = false, bool? continueOnFailure = null,
        string? projectName = null, string? plcPath = null)
    {
        if (routine.ValueKind != JsonValueKind.Object) return ToolResult.Error("InvalidRoutine", "routine must be a routine.v1 JSON object.");
        byte[] bytes = Encoding.UTF8.GetBytes(routine.GetRawText());
        RoutineDocument document;
        try { document = RoutineCommand.Load(bytes, options); }
        catch (RoutineInvalidException error) { return Invalid(error); }
        if (!await Running.WaitAsync(0, cancellationToken))
            return ToolResult.Error("RoutineRunning", "Another routine is running in this Host; wait for it (routine_status) and run this one afterwards. Nothing ran.");
        try
        {
            var executor = new RoutineExecutor(new HostRoutineChannel(new TiaTools(bridge, options)), options.ArtifactsDirectory, ToolProgress.Stage);
            var summary = await executor.RunAsync(document, bytes, new RoutineRunOptions(dryRun, noSave, continueOnFailure, projectName, plcPath, "mcp"), cancellationToken);
            return ToolResult.Of(summary, summary["exitCode"]?.GetValue<int>() != RoutineExecutor.ExitSucceeded);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { return ToolResult.Failure(error, "RoutineJournalUnavailable"); }
        finally { Running.Release(); }
    }

    [McpServerTool(Name = "routine_status", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read a retained routine run by runId from its journal (routines/<runId>/journal.jsonl): the final summary, or after a Host or worker crash the steps it recorded, with changes dispatched but not finished marked outcomeUnknown (inspect them with change_status). Without runId, the newest runs (maxItems, default 20). Never resumes, retries or recovers.")]
    public CallToolResult Status(string? runId = null, int maxItems = 20)
    {
        if (maxItems is < 1 or > 200) return ToolResult.Error("InvalidRequest", "maxItems must be 1..200.");
        return ToolResult.Guard(() => runId is null ? RoutineExecutor.List(options.ArtifactsDirectory, maxItems) : RoutineExecutor.Status(options.ArtifactsDirectory, runId),
            "RoutineJournalUnreadable");
    }

    internal static CallToolResult Invalid(RoutineInvalidException error) =>
        ToolResult.Of(new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["code"] = error.Code,
                ["message"] = error.Message,
                ["problems"] = new JsonArray(error.Problems.Select(p => (JsonNode?)p).ToArray())
            }
        }, true);
}

/// <summary>The routine executor's calls, routed through the same Host methods as the MCP tools: change_prepare keeps its Host-side
/// gates (safety changes, upload references), change_apply always checkpoints and never saves, project_save saves once.</summary>
internal sealed class HostRoutineChannel(TiaTools tools) : IRoutineChannel
{
    public async Task<RoutineCall> SessionAsync(CancellationToken cancellationToken) => From(await tools.Status(cancellationToken));

    public async Task<RoutineCall> PrepareAsync(RoutineStep step, string? projectName, string? plcPath, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToElement(step.Payload);
        return From(await tools.ChangePrepare(step.Kind, payload, cancellationToken, projectName, plcPath, step.ScopePath));
    }

    public async Task<RoutineCall> ApplyAsync(string changeId, string previewHash, string idempotencyKey, bool compile, CancellationToken cancellationToken) =>
        From(await tools.ChangeApply(changeId, previewHash, idempotencyKey, checkpointSave: true, cancellationToken, compile: compile, save: false));

    public async Task<RoutineCall> SaveAsync(string? projectName, CancellationToken cancellationToken) => From(await tools.ProjectSave(cancellationToken, projectName));

    internal static RoutineCall From(CallToolResult result)
    {
        var node = result.StructuredContent is JsonElement content ? JsonNode.Parse(content.GetRawText()) as JsonObject : null;
        if (result.IsError != true) return new RoutineCall(node ?? new JsonObject());
        var error = node?["error"] as JsonObject;
        return RoutineCall.Failed(error?["code"]?.GetValue<string>() ?? "BridgeError", error?["message"]?.GetValue<string>() ?? "The call failed without a coded error.",
            error?["details"] as JsonObject);
    }
}
