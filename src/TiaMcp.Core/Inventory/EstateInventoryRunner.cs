using System.Text.Json.Nodes;
using TiaMcp.Core.Libraries;

namespace TiaMcp.Core.Inventory;

/// <summary>#366 project_estate_inventory: the Host-side loop. One worker call reads the portal context (and refuses the whole run
/// before any project is opened when the session is not an owned, empty Portal); then one call per project opens an owned copy,
/// reads and closes it. A refused project (a completed worker error) is that project's failure row and the run continues (unless
/// continueOnError is false); a lost Portal, a lost or timed-out worker call ends the run with that project's outcome unknown
/// and the rest not run. The time budget is checked before each project. The full report is always retained, also for a
/// stopped run, which is never reported complete.</summary>
public sealed class EstateInventoryRunner(IBridgeClient bridge, string artifactsRoot, Func<DateTimeOffset>? clock = null, Func<int, TimeSpan>? timeoutUnit = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    // Tests scale projectTimeoutSeconds down; the tool always uses seconds.
    private readonly Func<int, TimeSpan> _timeout = timeoutUnit ?? (seconds => TimeSpan.FromSeconds(seconds));

    public async Task<JsonObject> RunAsync(EstateInventory.Request request, CancellationToken cancellationToken)
    {
        var started = _now();
        var resolution = EstateInventory.ResolveInputs(request.Projects, request.Folder, request.Extensions, request.Recursive, request.MaxProjects);
        var context = JsonNode.Parse((await bridge.CallAsync("project_estate_inventory_context", new { }, cancellationToken)).GetRawText())!.AsObject();
        var portal = context["portal"] as JsonObject ?? new JsonObject();
        portal["productsStatus"] = context["productsStatus"]?.DeepClone();
        string reportId = "pe-" + Guid.NewGuid().ToString("N");
        string workDirectory = Path.Combine(Path.GetFullPath(artifactsRoot), EstateInventory.WorkFolder);
        var entries = new JsonArray();
        string? stopped = null;
        JsonObject? inFlight = null;
        try
        {
            for (int index = 0; index < resolution.Paths.Count; index++)
            {
                string path = resolution.Paths[index];
                var kind = EstateInventory.Classify(path);
                var entry = new JsonObject { ["index"] = index, ["path"] = path, ["fileName"] = Path.GetFileName(path), ["kind"] = kind.Kind, ["fileVersion"] = kind.FileVersion };
                entries.Add(entry);
                if (stopped is null && (_now() - started).TotalSeconds >= request.MaxSeconds) stopped = "TimeBudgetExhausted";
                if (stopped is not null) { EstateInventory.NotRun(entry, stopped); continue; }
                cancellationToken.ThrowIfCancellationRequested();
                var projectStarted = _now();
                if (kind.ErrorCode is not null) EstateInventory.Failed(entry, kind.ErrorCode, kind.ErrorMessage!);
                else if (!File.Exists(path)) EstateInventory.Failed(entry, "InputNotFound", "The project file does not exist on the TIA host.");
                else if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) EstateInventory.Failed(entry, "UnsupportedInput", "A linked project file is not opened.");
                else
                {
                    var before = LibrarySweep.SourceState(path);
                    inFlight = entry;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    deadline.CancelAfter(_timeout(request.ProjectTimeoutSeconds));
                    try
                    {
                        var result = await bridge.CallAsync("project_estate_inventory_input", new
                        {
                            path,
                            includeDevices = request.IncludeDevices || request.IncludeDrives, // a drive's head module identity
                            includeDrives = request.IncludeDrives,
                            includeNetwork = request.IncludeNetwork,
                            maxItems = request.MaxItemsPerProject,
                            openMode = request.OpenMode,
                            artifactDirectory = workDirectory,
                        }, deadline.Token);
                        EstateInventory.Inventoried(entry, JsonNode.Parse(result.GetRawText())!.AsObject(), request);
                    }
                    catch (BridgeOperationException error)
                    {
                        EstateInventory.Failed(entry, error.Code, error.Message, error.Details);
                        // The Portal itself is gone or unusable: every later project would fail the same way.
                        if (EstateInventory.IsInfrastructure(error.Code)) stopped = error.Code;
                    }
                    catch (Exception error) when (error is OperationCanceledException or BridgeException && error is not BridgeOperationException
                        && deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                    {
                        // The worker keeps handling this project on its own and may still hold it open: nothing after it is started.
                        entry["status"] = "outcomeUnknown";
                        entry["error"] = new JsonObject { ["code"] = "ProjectTimeout", ["message"] = $"The project did not finish within projectTimeoutSeconds {request.ProjectTimeoutSeconds}; the worker finishes it on its own." };
                        stopped = "ProjectTimeout";
                    }
                    catch (BridgeException error)
                    {
                        // Not a refusal: the worker may still hold this project open, so nothing after it is started.
                        entry["status"] = "outcomeUnknown";
                        entry["error"] = new JsonObject { ["code"] = error.Code, ["message"] = error.Message };
                        stopped = "WorkerUnavailable";
                    }
                    inFlight = null;
                    entry["sourceState"] = LibrarySweep.SourceComparison(before, LibrarySweep.SourceState(path));
                }
                entry["elapsedSeconds"] = Math.Round((_now() - projectStarted).TotalSeconds, 1);
                if (stopped is null && !request.ContinueOnError && entry["status"]?.GetValue<string>() == "failed") stopped = "StoppedOnError";
            }
        }
        catch (OperationCanceledException)
        {
            // The caller is gone; the partial run is still retained (never complete) before the cancellation propagates.
            stopped = "Cancelled";
            if (inFlight is not null && inFlight["status"] is null)
            {
                inFlight["status"] = "outcomeUnknown";
                inFlight["error"] = new JsonObject { ["code"] = "Cancelled", ["message"] = "The call was cancelled while the worker handled this project; the worker finishes it on its own." };
            }
            for (int index = entries.Count; index < resolution.Paths.Count; index++)
            {
                var kind = EstateInventory.Classify(resolution.Paths[index]);
                var entry = new JsonObject { ["index"] = index, ["path"] = resolution.Paths[index], ["fileName"] = Path.GetFileName(resolution.Paths[index]), ["kind"] = kind.Kind, ["fileVersion"] = kind.FileVersion };
                EstateInventory.NotRun(entry, stopped); entries.Add(entry);
            }
            foreach (var entry in entries.OfType<JsonObject>().Where(e => e["status"] is null)) EstateInventory.NotRun(entry, stopped);
            EstateInventory.WriteReport(artifactsRoot, EstateInventory.Report(reportId, started, _now(), portal, request, resolution.Report, entries, stopped), request.Format == "csv");
            throw;
        }
        var report = EstateInventory.Report(reportId, started, _now(), portal, request, resolution.Report, entries, stopped);
        var artifacts = EstateInventory.WriteReport(artifactsRoot, report, request.Format == "csv");
        return EstateInventory.Bounded(report, artifacts);
    }

    /// <summary>A page of a retained report; never calls the worker.</summary>
    public JsonObject Page(EstateInventory.PageRequest page) => EstateInventory.Page(EstateInventory.ReadReport(artifactsRoot, page.ReportId), page);
}
