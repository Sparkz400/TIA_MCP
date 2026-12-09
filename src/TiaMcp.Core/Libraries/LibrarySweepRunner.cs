using System.Text.Json;
using System.Text.Json.Nodes;

namespace TiaMcp.Core.Libraries;

/// <summary>#365 library_compare_sweep: the Host-side loop. One worker call reads the reference metadata (and refuses the whole
/// sweep before any input is opened when the session or reference is unusable); then one call per input opens, compares and
/// closes that input. A refused input (a completed worker error) is that input's failure row and the sweep continues; a lost
/// transport, timeout or faulted worker ends the sweep with that input's outcome unknown and the rest not run. The time budget
/// is checked before each input. The full report is always retained, also for a stopped run, which is never reported complete.</summary>
public sealed class LibrarySweepRunner(IBridgeClient bridge, string artifactsRoot, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);

    public async Task<JsonObject> RunAsync(LibrarySweep.Request request, CancellationToken cancellationToken)
    {
        var started = _now();
        var resolution = LibrarySweep.ResolveInputs(request.Inputs, request.Folder, request.Pattern, request.Recursive, request.MaxInputs);
        var referenceResult = await bridge.CallAsync("library_compare_sweep_reference", new
        {
            libraryId = request.ReferenceLibraryId,
            includeMasterCopyDescriptions = request.IncludeMasterCopyDescriptions,
            maxRows = request.RowBudget,
        }, cancellationToken);
        var reference = JsonNode.Parse(referenceResult.GetRawText())!.AsObject();
        var referenceFacts = reference["facts"] as JsonObject ?? throw new BridgeException("InvalidResponse", "The worker answered the sweep reference without library metadata.");
        string reportId = "ls-" + Guid.NewGuid().ToString("N");
        string workDirectory = Path.Combine(Path.GetFullPath(artifactsRoot), LibrarySweep.ArtifactFolder);
        var entries = new JsonArray();
        string? stopped = null;
        JsonObject? inFlight = null;
        try
        {
            for (int index = 0; index < resolution.Paths.Count; index++)
            {
                string path = resolution.Paths[index];
                var kind = LibrarySweep.Classify(path);
                var entry = new JsonObject { ["index"] = index, ["path"] = path, ["kind"] = kind.Kind, ["tiaVersion"] = kind.TiaVersion };
                entries.Add(entry);
                if (stopped is null && (_now() - started).TotalSeconds >= request.MaxSeconds) stopped = "TimeBudgetExhausted";
                if (stopped is not null) { LibrarySweep.NotRun(entry, stopped); continue; }
                cancellationToken.ThrowIfCancellationRequested();
                if (kind.ErrorCode is not null) { LibrarySweep.Failed(entry, kind.ErrorCode, kind.ErrorMessage!); continue; }
                if (!File.Exists(path)) { LibrarySweep.Failed(entry, "InputNotFound", "The input file does not exist on the TIA host."); continue; }
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) { LibrarySweep.Failed(entry, "UnsupportedInput", "A linked input file is not opened."); continue; }
                var before = LibrarySweep.SourceState(path);
                inFlight = entry;
                try
                {
                    var result = await bridge.CallAsync("library_compare_sweep_input", new
                    {
                        referenceLibraryId = request.ReferenceLibraryId,
                        path,
                        includeMasterCopyDescriptions = request.IncludeMasterCopyDescriptions,
                        maxRows = request.RowBudget,
                        artifactDirectory = workDirectory,
                    }, cancellationToken);
                    LibrarySweep.Compared(entry, JsonNode.Parse(result.GetRawText())!.AsObject(), referenceFacts, request);
                }
                catch (BridgeOperationException error) { LibrarySweep.Failed(entry, error.Code, error.Message, error.Details); }
                catch (BridgeException error)
                {
                    // Not a refusal: the worker may still hold this input open, so nothing after it is started.
                    entry["status"] = "outcomeUnknown";
                    entry["error"] = new JsonObject { ["code"] = error.Code, ["message"] = error.Message };
                    stopped = "WorkerUnavailable";
                }
                inFlight = null;
                entry["sourceState"] = LibrarySweep.SourceComparison(before, LibrarySweep.SourceState(path));
            }
        }
        catch (OperationCanceledException)
        {
            // The caller is gone; the partial run is still retained (never complete) before the cancellation propagates.
            stopped = "Cancelled";
            if (inFlight is not null && inFlight["status"] is null)
            {
                inFlight["status"] = "outcomeUnknown";
                inFlight["error"] = new JsonObject { ["code"] = "Cancelled", ["message"] = "The call was cancelled while the worker handled this input; the worker finishes it on its own." };
            }
            for (int index = entries.Count; index < resolution.Paths.Count; index++)
            {
                var entry = new JsonObject { ["index"] = index, ["path"] = resolution.Paths[index], ["kind"] = LibrarySweep.Classify(resolution.Paths[index]).Kind };
                LibrarySweep.NotRun(entry, stopped); entries.Add(entry);
            }
            foreach (var entry in entries.OfType<JsonObject>().Where(e => e["status"] is null)) LibrarySweep.NotRun(entry, stopped);
            LibrarySweep.WriteReport(artifactsRoot, LibrarySweep.Report(reportId, started, _now(), reference, request, resolution.Report, entries, stopped), request.ReportFormat == "csv");
            throw;
        }
        var report = LibrarySweep.Report(reportId, started, _now(), reference, request, resolution.Report, entries, stopped);
        var artifacts = LibrarySweep.WriteReport(artifactsRoot, report, request.ReportFormat == "csv");
        return LibrarySweep.Bounded(report, artifacts);
    }

    /// <summary>A page of a retained report; never calls the worker.</summary>
    public JsonObject Page(LibrarySweep.PageRequest page) => LibrarySweep.Page(LibrarySweep.ReadReport(artifactsRoot, page.ReportId), page);
}
