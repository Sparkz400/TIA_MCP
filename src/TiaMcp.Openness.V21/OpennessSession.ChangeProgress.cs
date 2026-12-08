using System;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json.Linq;

namespace TiaMcp.Openness.V21
{
    internal sealed partial class OpennessSession
    {
        private static T MeasureChange<T>(EngineeringChange change, string phase, Func<T> body)
        {
            var entry = new JObject { ["phase"] = phase, ["startedAtUtc"] = DateTime.UtcNow.ToString("O"), ["state"] = "running" };
            change.PhaseTimings.Add(entry);
            SaveChangeProgress(change);
            var clock = Stopwatch.StartNew();
            bool failed = false;
            try { T value = body(); entry["state"] = "completed"; return value; }
            catch { failed = true; entry["state"] = "failed"; throw; }
            finally
            {
                entry["elapsedMilliseconds"] = clock.ElapsedMilliseconds; entry["finishedAtUtc"] = DateTime.UtcNow.ToString("O");
                try { SaveChangeProgress(change); }
                catch (Exception error) when (failed) { entry["progressWriteFailure"] = error.Message; }
            }
        }
        // A phase timed before the change writes anything (shared-mutation admission): kept in memory and written with the next
        // progress or journal write. A null change times nothing.
        private static T TimeChangePhase<T>(EngineeringChange change, string phase, Func<T> body, JObject extra = null)
        {
            if (change == null) return body();
            var started = DateTime.UtcNow; var clock = Stopwatch.StartNew(); string state = "failed";
            try { T value = body(); state = "completed"; return value; }
            finally { RecordChangePhase(change, phase, started, clock.ElapsedMilliseconds, state, extra); }
        }

        private static void RecordChangePhase(EngineeringChange change, string phase, DateTime startedUtc, long elapsedMilliseconds, string state = "completed", JObject extra = null)
        {
            var entry = new JObject { ["phase"] = phase, ["startedAtUtc"] = startedUtc.ToString("O"), ["state"] = state,
                ["elapsedMilliseconds"] = elapsedMilliseconds, ["finishedAtUtc"] = startedUtc.AddMilliseconds(elapsedMilliseconds).ToString("O") };
            if (extra != null) foreach (var property in extra.Properties()) entry[property.Name] = property.Value.DeepClone();
            change.PhaseTimings.Add(entry);
        }

        private static void SaveChangeProgress(EngineeringChange change)
        {
            string path = Path.Combine(change.Directory, "progress.json"), temporary = path + ".new";
            var receipt = new JObject { ["changeId"] = change.Id, ["state"] = change.State,
                ["phases"] = change.PhaseTimings.DeepClone(), ["automaticRetryAllowed"] = false };
            if (change.BatchProgress != null) receipt["batchProgress"] = change.BatchProgress.DeepClone();
            File.WriteAllText(temporary, receipt.ToString());
            if (File.Exists(path)) TiaMcp.Core.JournalFileReplacement.Replace(temporary, path); else File.Move(temporary, path);
        }
    }
}
