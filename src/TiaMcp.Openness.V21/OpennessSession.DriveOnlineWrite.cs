#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Download;
using Siemens.Engineering.Download.Configurations;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.DFI;
using Siemens.Engineering.MC.Drives.Enums;
using Siemens.Engineering.Online;
using Siemens.Engineering.Upload;
using Siemens.Engineering.Upload.Configurations;

namespace TiaMcp.Openness.V21
{
    // Changes to a real SINAMICS drive (SD-07), behind --physical-drive-online like the online read: online parameter writes,
    // online drive object activation, RAM-to-ROM as its own call, drive download and parameter upload. Each needs the drive's
    // device name, route and address, acknowledgeLiveTarget and its own acknowledgements; nothing is inferred and nothing is
    // retried or restored automatically, because a restore would be another unrequested write to a live drive. Logins and
    // passwords are never answered; Safety Integrated, commissioning, reset, save and identification parameters are never
    // written; a factory reset, security and data-protection settings are not reachable from here (WorkerSafetyGuard).
    // Not qualified: no physical drive was available when this was written.
    internal sealed partial class OpennessSession
    {
        private const string LiveDrive = "This changes a real drive and can move the machine it drives.";

        // Every row is resolved and its expected value checked before the first write; then each write is sent once, read
        // back and reported. The first row that is not written stops the rest; restoreRows undoes the written ones when the
        // caller sends them as a new call. Values stay in the drive's RAM: drive_online_ram_to_rom keeps them after power-off.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveOnlineParameterSet(JObject args)
        {
            RequirePhysicalDriveOnline();
            DriveOnlineRules.RequireAcknowledged(args, "acknowledgeLiveTarget", LiveDrive);
            var rows = DriveOnlineRules.WriteRows(args);
            var report = DriveOnlineConnected(args, "online parameter write", "DriveOnlineWriteFailed", (online, numbers, result) =>
            {
                DriveOnlineRules.RequireMatchingObjects((JObject)result["driveObjects"]);
                result["stage"] = "preflight";
                var plan = new List<(DriveOnlineRules.WriteRow Row, DriveParameter Parameter, object Value, JObject Before)>();
                var mismatches = new JArray();
                foreach (var row in rows)
                {
                    var driveObject = online.FirstOrDefault(o => o.DriveObjectNumber == row.DriveObject)
                        ?? throw new BridgeException("ObjectNotFound", "The drive has no online drive object " + row.DriveObject + "; nothing was written.");
                    var parameter = driveObject.Parameters.Find(row.Name);
                    if (parameter == null || !string.Equals(parameter.Name, row.Name, StringComparison.Ordinal))
                        throw new BridgeException("ParameterNotFound", "Drive object " + row.DriveObject + " has no parameter named exactly " + row.Name + "; nothing was written.");
                    if (DriveParameterProtected(parameter.Number)) throw DriveOnlineRules.ProtectedRefusal(row.Name, parameter.Number);
                    var current = DriveValue(parameter, out object before);
                    if (current.Value<string>("kind") != "scalar")
                        throw new BridgeException("UnsupportedParameterValue", "Only scalar values are written online; BICO interconnections and unreadable values are refused: " + row.Name);
                    if (!JToken.DeepEquals(current, row.Expected))
                    {
                        mismatches.Add(new JObject { ["driveObjectNumber"] = row.DriveObject, ["name"] = row.Name, ["expected"] = row.Expected.DeepClone(), ["current"] = current });
                        continue;
                    }
                    var converted = ConvertChangeValue(row.Value, before.GetType());
                    DriveWriteRules.RequireWithinLimits(row.Name, converted, DriveLimit(() => parameter.MinValue), DriveLimit(() => parameter.MaxValue));
                    plan.Add((row, parameter, converted, current));
                }
                if (mismatches.Count > 0)
                {
                    result["mismatches"] = mismatches;
                    throw new BridgeException("ExpectedValueMismatch", "The current value of " + mismatches.Count + " parameter(s) differs from expected (mismatches); nothing was written.");
                }
                result["stage"] = "write";
                var written = new JArray(); var restore = new JArray();
                result["rows"] = written; result["restoreRows"] = restore;
                BridgeException stop = null;
                foreach (var (row, parameter, value, before) in plan)
                {
                    var entry = new JObject
                    {
                        ["driveObjectNumber"] = row.DriveObject,
                        ["name"] = row.Name,
                        ["number"] = parameter.Number,
                        ["before"] = before,
                        ["requested"] = new JObject { ["kind"] = "scalar", ["type"] = value.GetType().FullName, ["text"] = DriveText(value) }
                    };
                    written.Add(entry);
                    if (stop != null) { entry["outcome"] = "notAttempted"; continue; }
                    Exception setter = null;
                    try { parameter.Value = value; }
                    catch (Exception ex) { setter = ex; entry["exceptionType"] = ex.GetType().FullName; entry["nativeMessage"] = ex.Message; }
                    var readback = DriveValue(parameter, out _);
                    entry["readback"] = readback;
                    string outcome = DriveOnlineRules.WriteOutcome(DriveText(value), before.Value<string>("text"), readback);
                    entry["outcome"] = outcome;
                    if (outcome == "written")
                        restore.Add(new JObject { ["driveObjectNumber"] = row.DriveObject, ["name"] = row.Name, ["expected"] = readback.DeepClone(), ["value"] = before.Value<string>("text") });
                    else
                        stop = new BridgeException(outcome == "notWritten" ? "DriveOnlineWriteRefused" : "DriveOnlineWriteOutcomeUnknown",
                            row.Name + " was " + (outcome == "notWritten" ? "not written" : "not confirmed by its readback") + (setter == null ? "" : " (" + setter.GetType().Name + ")")
                            + "; later rows were not attempted. See rows and restoreRows; nothing was retried or restored.");
                }
                if (stop != null) throw stop;
            });
            report["ramToRom"] = false;
            report["note"] = "Written to the drive's RAM and read back. The values are lost at power-off unless drive_online_ram_to_rom copies them; the offline project was not changed. restoreRows undoes this call when sent as a new drive_online_parameter_set.";
            return report;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveOnlineActivationSet(JObject args)
        {
            RequirePhysicalDriveOnline();
            DriveOnlineRules.RequireAcknowledged(args, "acknowledgeLiveTarget", LiveDrive);
            DriveOnlineRules.RequireAcknowledged(args, DriveActivationRules.Acknowledgement, "Activating or deactivating a drive object changes the drive's commissioning state.");
            var request = DriveOnlineRules.ActivationRequest(args);
            var report = DriveOnlineConnected(args, "online activation", "DriveOnlineActivationFailed", (online, numbers, result) =>
            {
                DriveOnlineRules.RequireMatchingObjects((JObject)result["driveObjects"]);
                var driveObject = online.FirstOrDefault(o => o.DriveObjectNumber == request.DriveObject)
                    ?? throw new BridgeException("ObjectNotFound", "The drive has no online drive object " + request.DriveObject + "; nothing was changed.");
                var activation = DriveOnlineFunctions(driveObject).DriveObjectFunctions?.DriveObjectActivation
                    ?? throw new BridgeException("UnsupportedCapability", "The online drive object exposes no DriveObjectFunctions.DriveObjectActivation.");
                string before = DriveActivationRules.StateOf(activation.ActivationState.ToString());
                result["before"] = before;
                if (before != request.ExpectedState)
                    throw new BridgeException("ExpectedValueMismatch", "Drive object " + request.DriveObject + " is " + (before ?? "in an undeclared state " + activation.ActivationState) + ", not " + request.ExpectedState + "; nothing was changed.");
                result["stage"] = "activation";
                var native = (DriveObjectActivationState)Enum.Parse(typeof(DriveObjectActivationState), DriveActivationRules.ActivationStates[request.State]);
                bool accepted = activation.ChangeActivationState(native);
                string after = DriveActivationRules.StateOf(activation.ActivationState.ToString());
                result["accepted"] = accepted; result["after"] = after;
                if (!accepted || after != request.State)
                    throw new BridgeException("DriveOnlineActivationFailed", "ChangeActivationState returned " + accepted + " and the drive object reads back as " + (after ?? "undeclared") + "; nothing was retried.");
            });
            report["note"] = "Changed online and read back; the offline project was not changed. Whether the drive keeps the state after power-off without drive_online_ram_to_rom is not observed.";
            return report;
        }

        // Copies RAM to ROM for every drive object of the drive. Its own call with its own acknowledgement; never part of a write.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveOnlineRamToRom(JObject args)
        {
            RequirePhysicalDriveOnline();
            DriveOnlineRules.RequireAcknowledged(args, "acknowledgeLiveTarget", LiveDrive);
            DriveOnlineRules.RequireAcknowledged(args, "acknowledgeRamToRom", "RAM-to-ROM makes the drive's current RAM values, of every drive object, the values it starts with after power-off.");
            var report = DriveOnlineConnected(args, "RAM to ROM", "DriveRamToRomFailed", (online, numbers, result) =>
            {
                DriveOnlineRules.RequireMatchingObjects((JObject)result["driveObjects"]);
                var first = online.FirstOrDefault() ?? throw new BridgeException("ObjectNotFound", "The drive lists no online drive object.");
                var domain = DriveOnlineFunctions(first).DriveDomainFunctions ?? throw new BridgeException("UnsupportedCapability", "The online drive object exposes no DriveDomainFunctions.");
                result["affectedDriveObjects"] = new JArray(numbers);
                result["calledThroughDriveObject"] = (int)first.DriveObjectNumber;
                result["stage"] = "ramToRom";
                bool copied = domain.PerformRAMtoROMCopyAllDriveObject();
                result["copied"] = copied;
                if (!copied) throw new BridgeException("DriveRamToRomFailed", "PerformRAMtoROMCopyAllDriveObject returned false; the drive's ROM may be unchanged or partly written. Nothing was retried.");
            });
            report["note"] = "RAM copied to ROM for every drive object of this drive.";
            return report;
        }

        private static OnlineDriveFunctionInterface DriveOnlineFunctions(OnlineDriveObject driveObject)
        {
            try { return driveObject.GetService<OnlineDriveFunctionInterface>() ?? throw new BridgeException("UnsupportedCapability", "The online drive object exposes no OnlineDriveFunctionInterface service."); }
            catch (EngineeringException error) { throw new BridgeException("UnsupportedCapability", "The online drive object's OnlineDriveFunctionInterface cannot be read: " + error.Message); }
        }

        // The first item of the drive's chain (its own item, then its parent items, then the device) offering service T.
        private static T DriveOnlineService<T>(DriveOnlineTarget target, out string path) where T : class, IEngineeringService
        {
            foreach (var (item, itemPath) in target.Chain)
            {
                T service = null;
                try { service = item.GetService<T>(); } catch (Exception) { }
                if (service != null) { path = itemPath; return service; }
            }
            path = null;
            return null;
        }

        // Downloads the project's drive configuration to the drive. TIA's questions are answered only from acknowledgements;
        // a check without one is left unchecked, a stop without acknowledgeStop answered NoAction, and anything else declined.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveOnlineDownload(JObject args)
        {
            RequirePhysicalDriveOnline();
            DriveOnlineRules.RequireAcknowledged(args, "acknowledgeLiveTarget", LiveDrive);
            string scope = args.Value<string>("scope") ?? "hardwareAndSoftware";
            var options = scope == "hardwareAndSoftware" ? DownloadOptions.Hardware | DownloadOptions.Software : scope == "software" ? DownloadOptions.Software
                : throw new BridgeException("InvalidRequest", "scope must be hardwareAndSoftware or software.");
            var target = DriveOnlineTargetOf(args);
            DriveOnlineRules.RequireDeviceName(args.Value<string>("expectedDeviceName"), target.Device.Name);
            EnsureProjectOffline(target.Project, write: false);
            if (target.Project.IsModified) throw new BridgeException("UnsavedProject", "Save the project before downloading; the download sends the project's current state.");
            if (target.Provider != null && target.Provider.State != OnlineState.Offline) throw new BridgeException("OfflineRequired", "The selected drive must be offline before the download route is configured.");
            var provider = DriveOnlineService<DownloadProvider>(target, out string providerPath) ?? throw new BridgeException("UnsupportedCapability", "Neither the drive's item nor its parent items offer DownloadProvider.");
            var report = DriveOnlineReport(target, args, "drive download");
            report["downloadItemPath"] = providerPath; report["scope"] = scope;
            var challenges = new PhysicalChallenges(args.Value<string>("trustedCertificateSha256"), "drive");
            report["onlineChallenges"] = challenges.Observed;
            var answers = new JArray(); report["downloadConfigurations"] = answers;
            bool sensitive = args.Value<bool?>("acknowledgeUnencryptedSensitiveData") == true, stopAllowed = args.Value<bool?>("acknowledgeStop") == true, start = args.Value<bool?>("startAfterDownload") == true;
            var configuration = provider.Configuration;
            BridgeException failure = null, callbackFailure = null;
            try
            {
                var route = PhysicalRoute(configuration, args, target.Addresses, "the selected drive's device", report);
                configuration.OnlineLegitimation += challenges.Answer;
                DownloadConfigurationDelegate Answer(bool pre) => request =>
                {
                    string type = request?.GetType().Name ?? "unknown";
                    var entry = new JObject { ["phase"] = pre ? "pre" : "post", ["type"] = type, ["message"] = request?.Message };
                    if (answers.Count < 64) answers.Add(entry);
                    string selection = DriveOnlineRules.DownloadAnswer(type, sensitive, stopAllowed, start, out string refusal);
                    if (selection == null)
                    {
                        callbackFailure = callbackFailure ?? new BridgeException(refusal, "TIA asked " + type + " (" + request?.Message + "); " + DriveOnlineRules.DownloadRemedy(refusal));
                        entry["selection"] = "declined"; entry["refusal"] = refusal;
                        if (DriveDeclineDownloadConfiguration(request)) return;
                        throw callbackFailure;
                    }
                    switch (request)
                    {
                        case DownloadCheckConfiguration check: check.Checked = true; break;
                        case StopModules stop: stop.CurrentSelection = StopModulesSelections.StopAll; break;
                        case StartModules startModules: startModules.CurrentSelection = selection == "StartModule" ? StartModulesSelections.StartModule : StartModulesSelections.NoAction; break;
                    }
                    entry["selection"] = selection;
                };
                report["stage"] = "download";
                report["downloadAttempted"] = true;
                var result = provider.Download(route, Answer(true), Answer(false), options);
                var messages = new JArray(); var budget = new ScanBudget(2000);
                SimulationDownloadMessages(result.Messages, messages, budget, 0);
                report["download"] = new JObject { ["state"] = result.State.ToString(), ["errors"] = result.ErrorCount, ["warnings"] = result.WarningCount, ["messages"] = messages, ["truncated"] = budget.Truncated };
                bool succeeded = CompilationEvidenceRules.IsSuccessfulTarget((JObject)report["download"], "errors", "truncated");
                report["downloadReportedSuccessful"] = succeeded;
                if (challenges.Failure != null) throw challenges.Failure;
                // A declined question does not prove that nothing was downloaded: when TIA still reports success, say so.
                if (callbackFailure != null && succeeded)
                    callbackFailure = new BridgeException(callbackFailure.Code, callbackFailure.Message + " TIA nevertheless reported the download as successful, so the drive may hold the downloaded configuration; check it in the TIA Portal before running the machine.");
                if (callbackFailure != null) throw callbackFailure;
                if (!succeeded)
                    throw new BridgeException("DriveDownloadFailed", "TIA reported download errors or incomplete diagnostics. The drive may hold a partial download; check it in the TIA Portal before running the machine.");
            }
            catch (Exception ex) { failure = PhysicalFailure(report, challenges, callbackFailure ?? ex, "DriveDownloadFailed"); }
            finally
            {
                configuration.OnlineLegitimation -= challenges.Answer;
                DriveOnlineLeaveOffline(target, report);
            }
            if (failure != null) throw new BridgeException(failure.Code, failure.Message, report);
            report["completed"] = true;
            report["note"] = "Downloaded. This route requests no RAM-to-ROM; whether the drive keeps the downloaded values after power-off is not observed (use drive_online_ram_to_rom). Check the drive before running the machine.";
            return report;
        }

        // A question without an acknowledged answer: a check stays unchecked, a stop is answered NoAction and a data block
        // reinitialization is declined as for a PLC. False for anything else, which the caller then refuses by exception.
        private static bool DriveDeclineDownloadConfiguration(DownloadConfiguration request)
        {
            switch (request)
            {
                case DownloadCheckConfiguration check: check.Checked = false; return true;
                case StopModules stop: stop.CurrentSelection = StopModulesSelections.NoAction; return true;
                default: return DeclineDownloadConfiguration(request);
            }
        }

        // Uploads the drive's parameters into the open project's drive. The project must be saved first, so that closing it
        // without saving discards the upload; it is never saved here.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private JObject DriveOnlineUpload(JObject args)
        {
            RequirePhysicalDriveOnline();
            DriveOnlineRules.RequireAcknowledged(args, "acknowledgeOverwriteOffline", "A parameter upload replaces the drive's parameters in the open project with the drive's.");
            var target = DriveOnlineTargetOf(args);
            DriveOnlineRules.RequireDeviceName(args.Value<string>("expectedDeviceName"), target.Device.Name);
            EnsureProjectOffline(target.Project);
            if (target.Project.IsModified) throw new BridgeException("UnsavedProject", "Save the project before uploading, so that closing it without saving discards the upload.");
            if (target.Provider != null && target.Provider.State != OnlineState.Offline) throw new BridgeException("OfflineRequired", "The selected drive must be offline before the upload route is configured.");
            var provider = DriveOnlineService<ParameterUploadProvider>(target, out string providerPath) ?? throw new BridgeException("UnsupportedCapability", "Neither the drive's item nor its parent items offer ParameterUploadProvider.");
            var report = DriveOnlineReport(target, args, "parameter upload");
            report["uploadItemPath"] = providerPath;
            var challenges = new PhysicalChallenges(args.Value<string>("trustedCertificateSha256"), "drive");
            report["onlineChallenges"] = challenges.Observed;
            var answers = new JArray(); report["uploadConfigurations"] = answers;
            bool overwrite = args.Value<bool?>("acknowledgeOverwriteOffline") == true, telegram = args.Value<bool?>("acknowledgeTelegramMismatch") == true;
            var configuration = provider.Configuration;
            BridgeException failure = null, callbackFailure = null;
            try
            {
                var route = PhysicalRoute(configuration, args, target.Addresses, "the selected drive's device", report);
                string address = PhysicalAddress(args);
                var configurationAddress = route.Addresses.Find(address) ?? route.Addresses.Create(address);
                configuration.OnlineLegitimation += challenges.Answer;
                report["stage"] = "parameterUpload";
                report["uploadAttempted"] = true;
                var upload = provider.ParameterUpload(route, configurationAddress, request => DriveUploadAnswer(request, overwrite, telegram, answers, ref callbackFailure));
                var messages = new JArray(); var budget = new ScanBudget(10000);
                StationUploadMessages(upload.Messages, messages, budget, 0);
                report["upload"] = new JObject { ["state"] = upload.State.ToString(), ["errors"] = upload.ErrorCount, ["warnings"] = upload.WarningCount, ["messages"] = messages, ["truncated"] = budget.Truncated };
                bool succeeded = CompilationEvidenceRules.IsSuccessfulTarget((JObject)report["upload"], "errors", "truncated");
                report["uploadReportedSuccessful"] = succeeded;
                if (challenges.Failure != null) throw challenges.Failure;
                if (callbackFailure != null && succeeded)
                    callbackFailure = new BridgeException(callbackFailure.Code, callbackFailure.Message + " TIA nevertheless reported the upload as successful, so the open project may hold it (projectModifiedAfter); close it without saving to discard it.");
                if (callbackFailure != null) throw callbackFailure;
                if (!succeeded)
                    throw new BridgeException("DriveUploadFailed", "TIA reported upload errors or incomplete messages; the project in memory may hold part of the upload. Close it without saving to discard it.");
            }
            catch (Exception ex) { failure = PhysicalFailure(report, challenges, callbackFailure ?? ex, "DriveUploadFailed"); }
            finally
            {
                configuration.OnlineLegitimation -= challenges.Answer;
                DriveOnlineLeaveOffline(target, report);
                report["projectModifiedAfter"] = target.Project.IsModified;
                report["projectSaved"] = false;
            }
            if (failure != null) throw new BridgeException(failure.Code, failure.Message, report);
            report["completed"] = true;
            report["note"] = "Uploaded into the open project in memory; it was not saved. Review it, then save it with project_save or close it without saving to discard the upload.";
            return report;
        }

        private static void DriveUploadAnswer(UploadConfiguration request, bool overwrite, bool telegram, JArray answers, ref BridgeException failure)
        {
            string type = request?.GetType().Name ?? "unknown";
            var entry = new JObject { ["type"] = type, ["message"] = request?.Message };
            if (answers.Count < 64) answers.Add(entry);
            bool? answer = DriveOnlineRules.UploadAnswer(type, overwrite, telegram, out string refusal);
            switch (request)
            {
                case OverwriteOfflineConfiguration offline: offline.Checked = answer == true; break;
                case OverrideTelegramMismatch mismatch: mismatch.Checked = answer == true; break;
            }
            entry["checked"] = answer == true;
            if (refusal != null)
            {
                entry["refusal"] = refusal;
                failure = failure ?? new BridgeException(refusal, "TIA asked " + type + " (" + request?.Message + ") and it was not confirmed" +
                    (refusal == "TelegramMismatchNotAcknowledged" ? "; repeat with acknowledgeTelegramMismatch:true only if the drive's telegram should replace the project's." : "; upload in the TIA Portal."));
            }
        }

        // After a download or upload the drive's online service is taken offline when TIA left it online.
        private static void DriveOnlineLeaveOffline(DriveOnlineTarget target, JObject report)
        {
            if (target.Provider == null) return;
            try { if (target.Provider.State == OnlineState.Offline) return; }
            catch (Exception) { }
            var failure = PhysicalGoOffline(target.Provider, report, null);
            if (failure != null) report["cleanupFailure"] = failure.Message;
        }
    }
}
