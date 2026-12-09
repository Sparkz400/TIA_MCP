#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.Online;

namespace TiaMcp.Openness.V21
{
    // Online access to a real SINAMICS drive (SD-06). drive_online_targets lists the route, the configured addresses and the
    // project's drive objects without going online. drive_online_read goes online to the drive at an expected address, lists
    // its online drive objects against the project's, reads the named parameters and goes offline again; it writes nothing.
    // Off unless the Host was started with --physical-drive-online, which passes the same flag to this worker; worker-owned
    // instances only. Route, TLS and login rules are the real-PLC ones (OpennessSession.PhysicalOnline.cs): the caller names
    // the PG/PC interface, target interface and the drive's expected IPv4 address, which the project must configure on the
    // drive's device; logins and passwords are never answered. Not qualified: no physical drive was available when this
    // was written, so which device item carries OnlineProvider and OnlineDriveObjectContainer is tried in order and reported.
    // Startdrive types stay in NoInlining methods reached through Startdrive(...).
    internal sealed partial class OpennessSession
    {
        private void RequirePhysicalDriveOnline()
        {
            if (!Program.PhysicalDriveOnline) throw new BridgeException("PhysicalDriveOnlineDisabled", "Online access to real drives is off. The Host must be started with --physical-drive-online.");
            EnsureAttached();
            if (!_ownsPortal) throw new BridgeException("OwnedSessionRequired", "Online access to real drives runs only in a worker-owned instance started with tia_start; a user-owned Portal is never taken online.");
        }

        private sealed class DriveOnlineTarget
        {
            internal Project Project; internal DriveHost Host; internal Device Device; internal string DevicePath;
            internal List<(DeviceItem Item, string Path)> Chain = new List<(DeviceItem, string)>();
            internal OnlineProvider Provider; internal string ProviderPath; internal List<string> Addresses;
        }

        /// <summary>The drive at hardwarePath, its device, the configured addresses of that device and the nearest item (the
        /// drive's own item first, then its parent items) that offers OnlineProvider.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private DriveOnlineTarget DriveOnlineTargetOf(JObject args)
        {
            var project = SelectProject(args);
            var host = DriveHostAt(project, new JObject { ["hardwarePath"] = args["hardwarePath"]?.DeepClone() });
            var target = new DriveOnlineTarget { Project = project, Host = host };
            IEngineeringObject current = host.Item; string path = host.Path;
            for (int depth = 0; current != null && depth < 66; depth++)
            {
                if (current is DeviceItem item) target.Chain.Add((item, path));
                else { target.Device = current as Device; target.DevicePath = path; break; }
                try { current = current.Parent; } catch (Exception) { break; }
                int cut = path.LastIndexOf("/items/", StringComparison.Ordinal);
                path = cut > 0 ? path.Substring(0, cut) : path;
            }
            if (target.Device == null) throw new BridgeException("UnsupportedCapability", "The device of the selected drive could not be resolved.");
            foreach (var (item, itemPath) in target.Chain)
            {
                OnlineProvider provider = null;
                try { provider = item.GetService<OnlineProvider>(); } catch (Exception) { }
                if (provider == null) continue;
                target.Provider = provider; target.ProviderPath = itemPath;
                break;
            }
            target.Addresses = PhysicalNodeAddresses(target.Device.DeviceItems);
            return target;
        }

        private static JObject DriveOnlineReport(DriveOnlineTarget target, JObject args, string purpose) => new JObject {
            ["purpose"] = purpose, ["target"] = "physical drive", ["project"] = ProjectInfo(target.Project), ["hardwarePath"] = target.Host.Path,
            ["deviceName"] = target.Device.Name, ["devicePath"] = target.DevicePath, ["onlineItemPath"] = target.ProviderPath,
            ["expectedAddress"] = args.Value<string>("expectedAddress"), ["cleanup"] = new JArray(), ["qualified"] = false };

        // The project's drive objects of the selected drive: number (null where Startdrive cannot read it) and name.
        private static List<(int? Number, string Name)> DriveOnlineOfflineObjects(DriveHost host)
        {
            var objects = host.Container.DriveObjects.Take(DriveOnlineRules.MaxDriveObjects + 1).ToList();
            var errors = new Exception[objects.Count];
            var numbers = DriveObjectNumbers(objects, errors);
            return objects.Select((driveObject, i) => (numbers[i], DriveObjectAttribute(driveObject, "Name"))).ToList();
        }

        // Read-only and offline: what drive_online_read needs to name its route. Nothing goes online.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveOnlineTargets(JObject args)
        {
            RequirePhysicalDriveOnline();
            var target = DriveOnlineTargetOf(args);
            var result = Envelope();
            result["hardwarePath"] = target.Host.Path;
            result["deviceName"] = target.Device.Name;
            result["devicePath"] = target.DevicePath;
            result["identity"] = DriveHostIdentity(target.Host.Item, target.Host.Path);
            result["onlineItemPath"] = target.ProviderPath;
            result["configuredAddresses"] = new JArray(target.Addresses);
            result["modes"] = target.Provider == null ? new JArray() : PhysicalModes(target.Provider.Configuration);
            var objects = DriveOnlineOfflineObjects(target.Host);
            result["driveObjects"] = new JArray(objects.Take(DriveOnlineRules.MaxDriveObjects).Select(o => new JObject { ["driveObjectNumber"] = o.Number, ["name"] = o.Name }));
            result["driveObjectsTruncated"] = objects.Count > DriveOnlineRules.MaxDriveObjects;
            result["wentOnline"] = false;
            result["note"] = target.Provider == null
                ? "Neither the drive's item nor its parent items offer OnlineProvider; drive_online_read cannot go online to this drive."
                : "Pass deviceName as expectedDeviceName, pick mode, pcInterface (name and number) and targetInterface from modes, and pass the drive's expectedAddress; it must be one of configuredAddresses.";
            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveOnlineRead(JObject args)
        {
            RequirePhysicalDriveOnline();
            var selection = DriveOnlineRules.ParameterSelection(args);
            var budget = new ScanBudget(Limit(args, 500));
            var report = DriveOnlineConnected(args, "online drive read", "DriveOnlineReadFailed", (online, numbers, result) =>
            {
                result["stage"] = "readOnline";
                var rows = new JArray();
                foreach (var onlineObject in online)
                {
                    if (selection.DriveObjects != null && !selection.DriveObjects.Contains(onlineObject.DriveObjectNumber)) continue;
                    rows.Add(DriveOnlineObject(onlineObject, selection, budget));
                }
                result["objects"] = rows;
                result["missingDriveObjects"] = selection.DriveObjects == null ? new JArray() : new JArray(selection.DriveObjects.Where(n => !numbers.Contains(n)));
                result["truncated"] = budget.Truncated;
            });
            report["note"] = "Values were read online and the drive was taken offline again; nothing was written. Not qualified on a physical drive yet: check the values in the TIA Portal.";
            return report;
        }

        // The shared online session of drive_online_read and the online writes: the drive's device name is checked, the route
        // configured and the drive taken online; body receives the online drive objects (with driveObjects, the comparison
        // with the project's, already in the report), and the drive goes offline again in every case. A failure throws with
        // the report as details.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveOnlineConnected(JObject args, string purpose, string failureCode, Action<List<OnlineDriveObject>, List<int>, JObject> body)
        {
            var target = DriveOnlineTargetOf(args);
            DriveOnlineRules.RequireDeviceName(args.Value<string>("expectedDeviceName"), target.Device.Name);
            EnsureProjectOffline(target.Project, write: false);
            var report = DriveOnlineReport(target, args, purpose);
            var provider = target.Provider ?? throw new BridgeException("UnsupportedCapability", "Neither the selected drive's item nor its parent items offer OnlineProvider.");
            if (provider.State != OnlineState.Offline) throw new BridgeException("OfflineRequired", "The selected drive must be offline before a route is configured.");
            var offline = DriveOnlineOfflineObjects(target.Host);
            var challenges = new PhysicalChallenges(args.Value<string>("trustedCertificateSha256"), "drive");
            report["onlineChallenges"] = challenges.Observed;
            var configuration = provider.Configuration;
            BridgeException failure = null; bool connectAttempted = false;
            try
            {
                var route = PhysicalRoute(configuration, args, target.Addresses, "the selected drive's device", report);
                configuration.OnlineLegitimation += challenges.Answer;
                if (!configuration.ApplyConfiguration(route)) throw new BridgeException("PhysicalRouteUnavailable", "TIA did not accept the selected target interface for this connection.");
                report["stage"] = "goOnline";
                connectAttempted = true;
                var state = provider.GoOnline();
                if (challenges.Failure != null) throw challenges.Failure;
                if (state != OnlineState.Online) throw new BridgeException("PhysicalOnlineFailed", "The drive connection did not reach Online (state " + state + ").");
                report["stage"] = "online";
                var container = DriveOnlineContainer(target, report) ?? throw new BridgeException("UnsupportedCapability", "Online, but neither the drive's item nor its parent items offer OnlineDriveObjectContainer.");
                var online = container.OnlineDriveObjects.Take(DriveOnlineRules.MaxDriveObjects + 1).ToList();
                var numbers = online.Take(DriveOnlineRules.MaxDriveObjects).Select(o => (int)o.DriveObjectNumber).ToList();
                var compared = DriveOnlineRules.CompareObjects(offline.Select(o => o.Number).ToList(), numbers);
                compared["onlineTruncated"] = online.Count > DriveOnlineRules.MaxDriveObjects;
                report["driveObjects"] = compared;
                body(online.Take(DriveOnlineRules.MaxDriveObjects).ToList(), numbers, report);
                if (challenges.Failure != null) throw challenges.Failure;
            }
            catch (Exception ex) { failure = PhysicalFailure(report, challenges, ex, failureCode); }
            finally
            {
                if (connectAttempted) failure = PhysicalGoOffline(provider, report, failure);
                configuration.OnlineLegitimation -= challenges.Answer;
                report["projectModifiedAfter"] = target.Project.IsModified;
            }
            if (failure != null) throw new BridgeException(failure.Code, failure.Message, report);
            report["completed"] = true;
            return report;
        }

        // The drive's own item first, then its parent items; which one carries the online container is reported.
        private static OnlineDriveObjectContainer DriveOnlineContainer(DriveOnlineTarget target, JObject report)
        {
            foreach (var (item, path) in target.Chain)
            {
                OnlineDriveObjectContainer container = null;
                try { container = item.GetService<OnlineDriveObjectContainer>(); } catch (Exception) { }
                if (container == null) continue;
                report["onlineContainerPath"] = path;
                return container;
            }
            return null;
        }

        // One online drive object: the named parameters (Parameters first, then ReadParameters) and every index of the
        // numbered ones, each row shaped like a drive_observe row so a later online write can name its value as expected.
        private static JObject DriveOnlineObject(OnlineDriveObject driveObject, DriveOnlineRules.Selection selection, ScanBudget budget)
        {
            var parameters = new JArray(); var missing = new JArray(); var errors = new JArray();
            void Add(JObject row, string source)
            {
                row["source"] = source;
                if (budget.Take()) parameters.Add(row);
            }
            foreach (string name in selection.Names)
            {
                if (budget.Truncated) break;
                bool found = false;
                try { var parameter = driveObject.Parameters.Find(name); if (parameter != null) { Add(DriveParameterRow(parameter), "Parameters"); found = true; } }
                catch (Exception ex) { errors.Add(new JObject { ["parameter"] = name, ["source"] = "Parameters", ["exceptionType"] = ex.GetType().Name }); }
                if (!found)
                {
                    try { var parameter = driveObject.ReadParameters.Find(name); if (parameter != null) { Add(DriveReadParameterRow(parameter), "ReadParameters"); found = true; } }
                    catch (Exception ex) { errors.Add(new JObject { ["parameter"] = name, ["source"] = "ReadParameters", ["exceptionType"] = ex.GetType().Name }); }
                }
                if (!found) missing.Add(name);
            }
            if (selection.Numbers.Count > 0 && !budget.Truncated)
            {
                // Parameters first; ReadParameters only for numbers not found there (p- and r-parameter numbers do not overlap).
                var fromParameters = new HashSet<int>(); var fromRead = new HashSet<int>();
                bool visitLimit = false;
                try
                {
                    int visited = 0;
                    foreach (var parameter in driveObject.Parameters)
                    {
                        if (++visited > 50000) { visitLimit = true; break; }
                        if (!selection.Numbers.Contains(parameter.Number)) continue;
                        fromParameters.Add(parameter.Number); Add(DriveParameterRow(parameter), "Parameters");
                        if (budget.Truncated) break;
                    }
                }
                catch (Exception ex) { errors.Add(new JObject { ["source"] = "Parameters", ["exceptionType"] = ex.GetType().Name }); }
                if (!budget.Truncated && selection.Numbers.Any(n => !fromParameters.Contains(n)))
                {
                    try
                    {
                        int visited = 0;
                        foreach (var parameter in driveObject.ReadParameters)
                        {
                            if (++visited > 50000) { visitLimit = true; break; }
                            if (!selection.Numbers.Contains(parameter.Number) || fromParameters.Contains(parameter.Number)) continue;
                            fromRead.Add(parameter.Number); Add(DriveReadParameterRow(parameter), "ReadParameters");
                            if (budget.Truncated) break;
                        }
                    }
                    catch (Exception ex) { errors.Add(new JObject { ["source"] = "ReadParameters", ["exceptionType"] = ex.GetType().Name }); }
                }
                if (!budget.Truncated)
                    foreach (int number in selection.Numbers.Where(n => !fromParameters.Contains(n) && !fromRead.Contains(n))) missing.Add(number);
                if (visitLimit) errors.Add(new JObject { ["reason"] = "A parameter list exceeded 50000 entries; numbers beyond it were not searched." });
            }
            return new JObject { ["driveObjectNumber"] = (int)driveObject.DriveObjectNumber, ["name"] = DriveObjectAttribute(driveObject, "Name"),
                ["parameters"] = parameters, ["missing"] = missing, ["errors"] = errors };
        }
    }
}
