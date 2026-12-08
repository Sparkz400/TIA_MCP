using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using TiaMcp.Core;
using TiaMcp.Core.Engineering;

namespace TiaMcp.Host;

/// <summary>
/// The --routine verb: TiaMcp.Host.exe --routine &lt;file&gt; (--attach &lt;pid|projectName&gt; | --open &lt;project.ap21&gt;) [--routine-dry-run]
/// [--no-save] [--continue-on-failure] [--routine-json] [Host options]. Starts the normal worker with the normal Host options (so every
/// gate applies), opens one session, runs the routine through the same executor as routine_run, detaches, prints the JSON summary
/// to stdout and a human log to stderr. Exit 0: the run completed as configured (continue-on-failure steps may have failed);
/// 1: a required step, the final save or the session failed; 2: the routine or the options are invalid, or contradict the session.
/// </summary>
public static class RoutineCommand
{
    public sealed record Arguments(string RoutinePath, string? Attach, string? Open, bool DryRun, bool NoSave, bool ContinueOnFailure, bool JsonOnly, HostOptions Host);

    private static readonly Lazy<IReadOnlySet<string>> Kinds = new(() => RoutineDocument.KindsOf(TiaResources.Contract("change-kinds.v1.json")));

    /// <summary>Validates routine bytes against the shipped change-kind catalog and this Host's artifact directory.</summary>
    internal static RoutineDocument Load(byte[] bytes, HostOptions options) => RoutineDocument.Parse(bytes, Kinds.Value, options.ArtifactsDirectory);

    /// <summary>Splits the routine options from the Host options; throws ArgumentException for an invalid command line.</summary>
    public static Arguments Parse(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("--routine requires a routine file path.");
        string path = Path.GetFullPath(args[0]);
        string? attach = null, open = null;
        bool dryRun = false, noSave = false, continueOnFailure = false, jsonOnly = false;
        var host = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--routine-dry-run": dryRun = true; break;
                case "--no-save": noSave = true; break;
                case "--continue-on-failure": continueOnFailure = true; break;
                case "--routine-json": jsonOnly = true; break;
                case "--attach":
                    if (attach is not null || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i])) throw new ArgumentException("--attach takes one process id or project name, once.");
                    attach = args[i]; break;
                case "--open":
                    if (open is not null || ++i >= args.Length || !args[i].EndsWith(".ap21", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(args[i]))
                        throw new ArgumentException("--open takes one absolute .ap21 project path, once.");
                    open = Path.GetFullPath(args[i]); break;
                case "--change-directory":
                    throw new ArgumentException("--change-directory is not offered: steps prepare under <--artifacts>/changes so change_status and change_restore find them; choose the root with --artifacts.");
                case "--routine":
                    throw new ArgumentException("--routine may be given once, as the first argument.");
                default: host.Add(args[i]); break;
            }
        }
        if ((attach is null) == (open is null)) throw new ArgumentException("--routine needs exactly one of --attach <pid|projectName> (a running TIA) or --open <project.ap21> (a worker-owned TIA).");
        var options = HostOptions.Parse(host.ToArray());
        if (options.NoNativeWorkers) throw new ArgumentException("--routine needs native workers; this Host has them disabled.");
        if (options.TiaVersion != 21) throw new ArgumentException("--routine runs on the V21 worker only; the V19 adapter is read-only.");
        if (options.Diagnose || options.CheckOpennessRegistration || options.AddInHandoff)
            throw new ArgumentException("--routine cannot be combined with --diagnose, --check-openness-registration or --addin-handoff.");
        return new Arguments(path, attach, open, dryRun, noSave, continueOnFailure, jsonOnly, options);
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter log, Func<HostOptions, (IBridgeClient Engineering, IAsyncDisposable Owner)>? connect = null)
    {
        Arguments arguments;
        RoutineDocument routine;
        byte[] bytes;
        try
        {
            arguments = Parse(args);
            var file = new FileInfo(arguments.RoutinePath);
            if (!file.Exists) throw new RoutineInvalidException(["the routine file does not exist"]);
            if (file.Length > RoutineDocument.MaxBytes) throw new RoutineInvalidException([$"the routine file is {file.Length} bytes; at most {RoutineDocument.MaxBytes} bytes (4 MiB) are accepted"]);
            bytes = await File.ReadAllBytesAsync(arguments.RoutinePath);
            routine = Load(bytes, arguments.Host);
        }
        catch (RoutineInvalidException error) { return Write(output, Problem(error.Code, error.Message, error.Problems), RoutineExecutor.ExitConfiguration); }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or FormatException)
        { return Write(output, Problem("InvalidRoutineCommand", error is IOException or UnauthorizedAccessException ? ToolResult.FileFailure : error.Message, null), RoutineExecutor.ExitConfiguration); }
        Action<string> human = arguments.JsonOnly ? _ => { } : line => log.WriteLine("routine: " + line);
        var (engineering, owner) = connect?.Invoke(arguments.Host) ?? Connect(arguments.Host);
        var tools = new TiaTools(engineering, arguments.Host);
        JsonObject result;
        int exit;
        var detach = new JsonObject();
        try
        {
            var session = await Session(tools, arguments, human);
            if (session.Error is { } refused) { result = refused; exit = session.Exit; }
            else
            {
                var executor = new RoutineExecutor(new HostRoutineChannel(tools), arguments.Host.ArtifactsDirectory, human);
                result = await executor.RunAsync(routine, bytes, new RoutineRunOptions(arguments.DryRun, arguments.NoSave, arguments.ContinueOnFailure ? true : null,
                    session.ProjectName, null, "cli"), CancellationToken.None);
                exit = result["exitCode"]!.GetValue<int>();
            }
            result["connection"] = session.Connection;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { result = Problem("RoutineJournalUnavailable", ToolResult.FileFailure, null); exit = RoutineExecutor.ExitFailed; }
        finally
        {
            // A worker-owned instance (--open) closes its projects without saving here; an attached TIA is only detached.
            try
            {
                var detached = JsonNode.Parse((await engineering.CallAsync("detach", new { waitForExitSeconds = 60 })).GetRawText())!.AsObject();
                foreach (var name in new[] { "projectsClosed", "processExited", "processExitVerified" })
                    if (detached[name] is { } value) detach[name] = value.DeepClone();
                detach["detached"] = true;
                human("detached");
            }
            catch (BridgeException error) { detach["detached"] = false; detach["error"] = error.Code + ": " + error.Message; human("detach failed: " + error.Code + ": " + error.Message); }
            await owner.DisposeAsync();
        }
        if (result["connection"] is JsonObject connection) connection["detach"] = detach;
        return Write(output, result, exit);
    }

    private sealed record SessionResult(JsonObject Connection, string? ProjectName, JsonObject? Error = null, int Exit = 0);

    // --attach: an exact process id, or the one running TIA whose open project has that name. --open: a new worker-owned TIA with
    // the project opened read-write, the only session in which the routine's final project_save is admitted.
    private static async Task<SessionResult> Session(TiaTools tools, Arguments arguments, Action<string> log)
    {
        var connection = new JsonObject();
        SessionResult Failed(RoutineCall call, int exit = RoutineExecutor.ExitFailed) =>
            new(connection, null, Problem(call.ErrorCode!, call.ErrorMessage!, null), exit);
        if (arguments.Open is { } path)
        {
            connection["mode"] = "open";
            connection["projectPath"] = path;
            log("starting a worker-owned TIA instance");
            var started = HostRoutineChannel.From(await tools.Start(CancellationToken.None));
            if (!started.Ok) return Failed(started);
            log("opening " + path);
            var opened = HostRoutineChannel.From(await tools.ProjectOpen(path, CancellationToken.None));
            if (!opened.Ok) return Failed(opened);
            connection["processId"] = started.Result?["processId"]?.DeepClone();
            string? name = opened.Result?["project"]?["name"]?.GetValue<string>();
            connection["projectName"] = name;
            return new(connection, name);
        }
        connection["mode"] = "attach";
        string target = arguments.Attach!;
        int processId;
        string? projectName = null;
        if (!int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out processId))
        {
            var discovered = HostRoutineChannel.From(await tools.Discover(CancellationToken.None));
            if (!discovered.Ok) return Failed(discovered);
            var matches = (discovered.Result?["processes"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(p => p["projectPath"]?.GetValue<string>() is string projectPath && string.Equals(Path.GetFileNameWithoutExtension(projectPath), target, StringComparison.Ordinal)).ToList();
            if (matches.Count != 1)
                return new(connection, null, Problem("RoutineProjectMismatch", matches.Count == 0
                    ? "No running TIA V21 has a project named \"" + target + "\" open (tia_discover). Nothing ran."
                    : matches.Count + " running TIA instances have a project named \"" + target + "\" open; attach by process id. Nothing ran.", null), RoutineExecutor.ExitConfiguration);
            processId = matches[0]["processId"]!.GetValue<int>();
            projectName = target;
        }
        connection["processId"] = processId;
        log("attaching to TIA process " + processId);
        var attached = HostRoutineChannel.From(await tools.Attach(processId, CancellationToken.None));
        if (!attached.Ok) return Failed(attached);
        connection["projectName"] = projectName;
        return new(connection, projectName);
    }

    private static (IBridgeClient, IAsyncDisposable) Connect(HostOptions options)
    {
        var bridge = HostBridge.Create(options);
        return (HostBridge.Engineering(bridge, options), bridge);
    }

    private static JsonObject Problem(string code, string message, IReadOnlyList<string>? problems)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (problems is not null) error["problems"] = new JsonArray(problems.Select(p => (JsonNode?)p).ToArray());
        return new JsonObject { ["error"] = error };
    }

    private static int Write(TextWriter output, JsonObject result, int exit)
    {
        result["exitCode"] = exit;
        output.WriteLine(result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        output.Flush();
        return exit;
    }
}
