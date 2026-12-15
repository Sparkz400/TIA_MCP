using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

namespace TiaMcp.Openness.V21
{
    /// <summary>All methods execute serially on the worker's STA thread. Online credential provisioning is restricted to verified owned local PLCSIM targets.</summary>
    internal sealed partial class OpennessSession : OpennessTraversal, IDisposable
    {
        private readonly string _apiDirectory;
        private TiaPortal _portal;
        private OwnedQualificationPortal _ownedQualificationPortal;
        private bool _ownsPortal;
        private int? _processId;
        private Project _scratchProject;
        private readonly NativeRuntimeLifetime _simulationRuntimeLifetime = new NativeRuntimeLifetime();

        internal OpennessSession(string apiDirectory, bool componentQualification = false) { _apiDirectory = apiDirectory; _componentQualificationEnabled = componentQualification; }
        internal OpennessSession(string apiDirectory, bool componentQualification, bool testSuiteScopeProbe) : this(apiDirectory, componentQualification)
        { _testSuiteScopeProbe = testSuiteScopeProbe; }
        internal OpennessSession(string apiDirectory, bool componentQualification, bool testSuiteScopeProbe, bool testSuiteQualification) : this(apiDirectory, componentQualification, testSuiteScopeProbe)
        {
#if TESTSUITE_QUALIFICATION
            _testSuiteQualification = testSuiteQualification;
#else
            if (testSuiteQualification) throw new BridgeException("TestSuiteProfileUnqualified", "This build contains no native qualification entry point.");
#endif
        }

        internal OpennessSession(string apiDirectory, bool componentQualification, bool testSuiteScopeProbe, bool testSuiteQualification, bool translationQualification, bool libraryIntegrateApply = false) : this(apiDirectory, componentQualification, testSuiteScopeProbe, testSuiteQualification)
        { _translationQualification = translationQualification; _libraryIntegrateApplyEnabled = libraryIntegrateApply; }

        internal JObject Execute(string operation, JObject arguments)
        {
            if (_translationLease != null && operation != "translation_stage" && operation != "translation_end")
                throw new BridgeException("ResourceBusy", "The translation session owns native exclusive access.");
            if (_testSuiteSession != null && operation != "testsuite_style_end" && operation != "testsuite_style_observe" &&
                operation != "testsuite_style_checkpoint" && operation != "testsuite_style_run" && operation != "testsuite_style_verify" &&
                operation != "testsuite_style_restore" && operation != "testsuite_style_reconcile")
                throw new BridgeException("ResourceBusy", "The owning-worker Test Suite session holds exclusive access.");
            if (IsSharedMutation(operation))
                throw new BridgeException("MutationAdmissionRequired", "This mutation requires shared resource admission through the current Host dispatcher.");
            if (_sharedMutationLease != null && operation != "mutation_dispatch" && operation != "mutation_end")
                throw new BridgeException("ResourceBusy", "The native shared mutation dispatch owns exclusive access.");
            if (_watchLease != null && operation != "watch_checkpoint" && operation != "watch_apply_native" && operation != "watch_end")
                throw new BridgeException("ResourceBusy", "The native watch dispatch owns exclusive access.");
            ObserveIndexOperation(operation);
            // Kept fingerprint content survives only the prepare/admission/apply/status steps of a prepared change.
            if (!FingerprintContentRules.Keeps(operation, arguments?["kind"]?.Type == JTokenType.String ? arguments.Value<string>("kind") : null,
                    arguments?["operation"]?.Type == JTokenType.String ? arguments.Value<string>("operation") : null,
                    (arguments?["arguments"] as JObject)?["changeId"]?.Type == JTokenType.String ? arguments["arguments"].Value<string>("changeId") : null,
                    _sharedMutationOperation, _sharedMutationArguments?["changeId"]?.Type == JTokenType.String ? _sharedMutationArguments.Value<string>("changeId") : null))
            {
                // With reuse on, a pure read keeps the content; the saved-state marker still guards it (FingerprintContentRules.KeepsAcrossRead).
                if (!FingerprintReuse || !FingerprintContentRules.KeepsAcrossRead(operation)) _projectContent.Clear();
                _projectContentDrops++;
            }
            // A kept screen capture survives only the reads of the capture workflow (ClassicScreenReuseRules.KeepsCapture).
            if (!TiaMcp.Model.ClassicScreenReuseRules.KeepsCapture(operation)) _classicScreenCapture = null;
            try { return Dispatch(operation, arguments); }
            // TIA refuses exports and other writes in a secondary (read-only) project; report that as the typed read-only refusal.
            catch (EngineeringTargetInvocationException ex) when (ex.Message.IndexOf("read-only context", StringComparison.OrdinalIgnoreCase) >= 0
                && _portal != null && _portal.Projects.Any(project => !project.IsPrimary))
            {
                throw new BridgeException("ReadOnlyProject", "TIA refuses this operation in a read-only (secondary) project: " + ex.Message);
            }
        }

        private JObject Dispatch(string operation, JObject arguments)
        {
            switch (operation)
            {
                case "addin_owner_context": return AddInOwnerContext(arguments);
                case "translation_fixture": return TranslationFixture(arguments);
                case "translation_capture": return CaptureTranslations(arguments);
                case "translation_categories": return TranslationCategories(arguments);
                case "translation_begin": return TranslationBegin(arguments);
                case "translation_stage": return TranslationStage(arguments);
                case "translation_end": return TranslationEnd(arguments);
                case "project_text_export": return ProjectTextExport(arguments);
                case "testsuite_style_begin": return TestSuiteBegin(arguments);
                case "testsuite_scope_probe": return TestSuiteScopeProbe(arguments);
#if TESTSUITE_QUALIFICATION
                case "testsuite_qualification_prepare": return TestSuiteQualificationPrepare(arguments);
                case "testsuite_qualification_fault": return TestSuiteQualificationFault(arguments);
#endif
                case "testsuite_style_prerequisites": return TestSuitePrerequisites(arguments);
                case "testsuite_application_inventory": return TestSuiteApplicationInventory(arguments);
                case "testsuite_system_inventory": return TestSuiteSystemInventory(arguments);
                case "testsuite_style_observe": return TestSuiteStage("observe", arguments);
                case "testsuite_style_checkpoint": return TestSuiteStage("checkpoint", arguments);
                case "testsuite_style_run": return TestSuiteStage("run", arguments);
                case "testsuite_style_verify": return TestSuiteStage("verify", arguments);
                case "testsuite_style_restore": return TestSuiteStage("restore", arguments);
                case "testsuite_style_reconcile": return TestSuiteStage("reconcile", arguments);
                case "testsuite_style_end": return TestSuiteEnd(arguments);
                case "mutation_begin": return SharedMutationBegin(arguments);
                case "mutation_dispatch": return SharedMutationDispatch(arguments);
                case "mutation_end": return SharedMutationEnd(arguments);
                case "simulation_provision_reconcile_verify": return SimulationProvisionReconcileVerify(arguments);
                case "engineering_admission_reconcile_verify": return AdmissionReconcileVerify(arguments);
                case "component_window_plan": return ComponentWindowPlan(arguments);
                case "component_window_bind": return ComponentWindowBind(arguments);
                case "component_window_source": return ComponentWindowSourceObservation(arguments);
                case "component_window_read": return ComponentWindowRead(arguments);
                case "watch_read_native": return WatchRead(arguments);
                case "watch_capture_instance_native": return WatchCaptureInstance(arguments);
                case "watch_begin": return WatchBegin(arguments);
                case "watch_checkpoint": return WatchCheckpoint(arguments);
                case "watch_apply_native": return WatchApply(arguments);
                case "watch_end": return WatchEnd(arguments);
                case "watch_restore_native": return WatchRestore(arguments);
                case "watch_fixture_seed": return WatchFixtureSeed(arguments);
                case "watch_authoring_source_negative": return WatchAuthoringSourceNegative(arguments);
                case "bridge_info": return BridgeInfo();
                case "discover": return Discover();
                case "attach": return Attach(arguments);
                case "start": return Start();
                case "session_status": return ReadSessionStatus();
                case "detach": return Detach(arguments);
                case "project_inventory": return Inventory(arguments);
                case "project_properties": return ProjectProperties(arguments);
                case "project_archive": return ProjectArchive(arguments);
                case "device_inventory_capture": return CaptureDeviceInventory(arguments);
                case "hmi_inspect": return HmiInspect(arguments);
                case "hmi_classic_screen_capture": return CaptureClassicScreen(arguments);
                case "hmi_content_fingerprint": return HmiContentFingerprint(arguments);
                case "hmi_classic_screen_compose": return ClassicScreenCompose(arguments);
                case "hmi_classic_tag_references": return ClassicTagReferences(arguments);
                case "hmi_classic_tag_tables": return ClassicTagTablesRead(arguments);
                case "plc_tag_references": return PlcTagReferences(arguments);
                case "hmi_references": return HmiReferences(arguments);
                case "hmi_capabilities": return HmiCapabilities(arguments);
                case "project_index": return ProjectIndex(arguments);
                case "project_model": return ProjectModel(arguments);
                case "block_read": return BlockRead(arguments);
                case "xref_query": return XrefQuery(arguments);
                case "catalog_query": return CatalogQuery(arguments);
                case "scratch_create": return ScratchCreate(arguments);
                case "project_open": return ProjectOpen(arguments);
                case "project_close": return ProjectClose(arguments);
                case "project_save": return ProjectSave(arguments);
                case "plc_physical_targets": return PhysicalTargets(arguments);
                case "plc_physical_online_compare": return PhysicalOnlineCompare(arguments);
                case "plc_physical_station_upload": return PhysicalStationUpload(arguments);
                case "plc_physical_download": return PhysicalDownload(arguments);
                case "project_open_copy": return ProjectOpenCopy(arguments);
                case "project_retrieve": return ProjectRetrieve(arguments);
                case "plc_compare": return PlcCompare(arguments);
                case "software_inspect": return SoftwareInspect(arguments);
                case "type_read": return TypeRead(arguments);
                case "tag_table_read": return TagTableRead(arguments);
                case "block_interface": return BlockInterface(arguments);
                case "hardware_inspect": return HardwareInspect(arguments);
                case "connection_inspect": return ConnectionInspect(arguments);
                case "hardware_gsd_export": return HardwareGsdExport(arguments);
                case "hardware_service_probe": return HardwareServiceProbe(arguments);
                case "cax_export": return CaxExport(arguments);
                case "technology_read": return TechnologyRead(arguments);
                case "technology_connection_catalog": return TechnologyConnectionCatalog(arguments);
                case "drive_io_address_band_plan": return DriveIoAddressBandPlan(arguments);
                case "plc_alarm_inspect": return PlcAlarmInspect(arguments);
                case "opcua_engineering_inspect": return OpcUaEngineeringInspect(arguments);
                case "opcua_engineering_export": return OpcUaEngineeringExport(arguments);
                case "drive_observe": return Startdrive(() => DriveObserve(arguments));
                case "drive_advanced_parameters_probe": return Startdrive(() => DriveAdvancedParametersProbe(arguments));
                case "drive_online_targets": return Startdrive(() => DriveOnlineTargets(arguments));
                case "drive_online_read": return Startdrive(() => DriveOnlineRead(arguments));
                case "drive_online_parameter_set": return Startdrive(() => DriveOnlineParameterSet(arguments));
                case "drive_online_activation_set": return Startdrive(() => DriveOnlineActivationSet(arguments));
                case "drive_online_ram_to_rom": return Startdrive(() => DriveOnlineRamToRom(arguments));
                case "drive_online_download": return Startdrive(() => DriveOnlineDownload(arguments));
                case "drive_online_upload": return Startdrive(() => DriveOnlineUpload(arguments));
                case "safety_inspect": return SafetyInspect(arguments);
                case "safety_review": return SafetyReview(arguments);
                case "access_inspect": return AccessInspect(arguments);
                case "certificate_inspect": return CertificateInspect(arguments);
                case "web_inspect": return WebInspect(arguments);
                case "vci_workspace_inspect": return VciWorkspaceInspect(arguments);
                case "safety_validation_inspect": return SafetyInspect(arguments, validation: true);
                case "safety_printout": return SafetyPrintoutCapture(arguments);
                case "call_graph": return CallGraph(arguments);
                case "instance_lookup": return LookUpInstances(arguments);
                case "symbol_trace": return SymbolTrace(arguments);
                case "change_impact": return ChangeImpact(arguments);
                case "engineering_read": return EngineeringRead(arguments);
                case "fixture_sources": return FixtureSources(arguments);
                case "plc_document_inventory": return PlcDocumentInventory(arguments);
                case "plc_loadable_generate": return PlcLoadableGenerate(arguments);
                case "change_prepare": return (arguments.Value<string>("kind") ?? "").StartsWith("library_", StringComparison.Ordinal) ? LibraryChangePrepare(arguments) : ChangePrepare(arguments);
                case "change_apply": return (arguments.Value<string>("changeId") ?? "").StartsWith("lib-", StringComparison.Ordinal) ? LibraryChangeApply(arguments) : ChangeApply(arguments);
                case "change_status": return (arguments.Value<string>("changeId") ?? "").StartsWith("lib-", StringComparison.Ordinal) ? LibraryChangeStatus(arguments) : ChangeStatus(arguments);
                case "change_restore": return (arguments.Value<string>("changeId") ?? "").StartsWith("lib-", StringComparison.Ordinal) ? LibraryChangeRestore(arguments) : ChangeRestore(arguments);
                case "library_open": return LibraryOpen(arguments);
                case "library_list": return LibraryList(arguments);
                case "library_query": return LibraryQuery(arguments);
                case "library_locate": return LibraryLocate(arguments);
                case "library_compare": return LibraryCompare(arguments);
                case "library_update_check": return LibraryUpdateCheck(arguments);
                case "library_export": return LibraryExport(arguments);
                case "library_close": return LibraryClose(arguments);
                case "library_capabilities": return LibraryCapabilities(arguments);
                case "library_compare_sweep_reference": return LibrarySweepReference(arguments);
                case "library_compare_sweep_input": return LibrarySweepInput(arguments);
                case "project_estate_inventory_context": return EstateContext(arguments);
                case "project_estate_inventory_input": return EstateInput(arguments);
                case "simulation_download": return SimulationDownload(arguments);
                case "simulation_provision_scratch_credential": return SimulationProvision(arguments);
                case "simulation_discovery_baseline": return SimulationDiscoveryBaselineOperation(arguments);
                case "plc_online_compare": return PlcOnlineCompare(arguments);
                case "db_snapshot_export": return DbSnapshotExport(arguments);
                case "plc_station_upload": return PlcStationUpload(arguments);
                case "object_resolve": return ObjectResolve(arguments);
                case "target_capabilities": return TargetCapabilities(arguments);
                case "object_schema": return ObjectSchema(arguments);
                case "object_service_probe": return ObjectServiceProbe(arguments);
                case "valid_types": return ValidTypes(arguments);
                default: throw new BridgeException("UnknownOperation", "Unknown worker operation: " + operation);
            }
        }

        private JObject BridgeInfo()
        {
            var result = Envelope();
            result["workerVersion"] = typeof(OpennessSession).Assembly.GetName().Version.ToString(3); // The product version (Directory.Build.props).
            result["tiaVersion"] = 21;
            result["apiDirectory"] = _apiDirectory;
            result["apiAssemblyVersion"] = typeof(TiaPortal).Assembly.GetName().Version.ToString();
            result["framework"] = ".NET Framework 4.8";
            result["architecture"] = Environment.Is64BitProcess ? "x64" : "x86";
            result["capabilities"] = Capabilities();
            ((JArray)result["capabilities"]).Add(AdvancedParametersCapability()); // #369: gate and last probe of the non-public fallback
            result["capabilityScope"] = "Static bridge summary only. Use target_capabilities for the selected native object and feature_catalog for versioned implementation/evidence contracts.";
            return result;
        }

        private static JArray Capabilities()
        {
            return new JArray(
                Capability("discover", "conditional", "Installed V21 Openness; discovery depends on current Windows session and Openness access."),
                Capability("attach", "conditional", "Requires an accessible V21 process and Openness authorization; attaches without opening or closing its projects."),
                Capability("project_inventory", "conditional", "Bounded offline device/address and block inventory including exposed software/safety units and generated system groups. Detailed inspection is provided by separate tools."),
                Capability("project_index", "conditional", "Bounded immutable metadata snapshots with authenticated pagination; external edits require explicit metadata verification, not a whole-project or logic revision."),
                Capability("project_model", "conditional", "Read-only versioned native hierarchy, bounded cached child/search queries, exact snapshot references, separately observed inspection/relationship evidence and portable JSON exports. Metadata does not certify content; hardware composition does not prove physical topology."),
                Capability("block_read", "conditional", "Native SimaticML XML export for eligible blocks; protected, inconsistent and F-system blocks can reject export."),
                Capability("xref_query", "conditional", "Native CrossReferenceService on the selected block or PLC; bounded result flattening with native locations."),
                Capability("start", "conditional", "Explicitly starts a worker-owned TIA instance without UI; disposal requests connection release. Siemens closes the instance when no other Openness client remains."),
                Capability("catalog_query", "conditional", "Queries the installed hardware catalog of the attached V21 instance; an open project is required."),
                Capability("scratch_create", "conditional", "Only a worker-owned empty TIA instance can create a uniquely named scratch project, one catalog-verified CPU and fixed SCL fixtures."),
                Capability("project_open", "conditional", "Existing .ap21 files can be opened in an empty worker-owned instance; no automatic upgrade. readOnly opens a secondary project on which every mutation is refused."),
                Capability("project_upgrade", "conditional", "Upgrades an owned copy of a V14-V20 project folder or archive to V21 with OpenWithUpgrade/RetrieveWithUpgrade; the source is hashed before and after and never opened. V13 and older are refused before any native call."),
                Capability("project_archive", "conditional", "Writes the saved open project to a new .zap21 archive under the artifacts directory with Project.Archive; the project is never saved or changed and unsaved edits are refused."),
                Capability("project_copy", "conditional", "Archives the saved open project and retrieves it into a new owned directory as a closed copy; the source is never saved or changed."),
                Capability("plc_compare", "conditional", "Bounded offline PlcSoftware.CompareTo tree against another PLC in the project or an open library; no online compare."),
                Capability("software_inspect", "conditional", "Tags/constants, types, software/safety units, block/DB interfaces and TO parameters via exposed services and native XML."),
                Capability("hardware_inspect", "conditional", "Offline hardware attributes, configured address ranges, network and exposed channel metadata; coverage varies by module."),
                Capability("drive_observe", "conditional", "Offline SINAMICS drive objects, parameters, BICO references and telegrams through the optional Startdrive Openness assembly; absent Startdrive reports UnsupportedCapability."),
                Capability("static_analysis", "conditional", "Native cross-reference call graphs, readers/writers, I/O associations and change impact. Indirect access and unresolved instance propagation remain explicit gaps."),
                Capability("recoverable_changes", "conditional", "Prepare/apply with preview hashes, conflict detection, recovery archive, persistent journal and compile results. Supported source/XML and typed engineering subsets only."),
                Capability("library_management", "conditional", "Managed global/project libraries, exact native type/version inspection, native copies, constrained authoring/update operations and durable resource journals. HMI products and native target qualification remain separate prerequisites."),
                Capability("safety_engineering", "conditional", "Exposed safety metadata/signatures and dedicated eligible F-block XML import. Protection is respected; safety acceptance/commissioning is outside this workflow."),
                Capability("simulation_download", "conditional", "Offline memory-card generation for an independently verified owned PLCSIM Advanced V8 instance; this operation never loads a physical PLC (see physical_plc)."),
                Capability("simulation_provision_scratch_credential", "conditional", "Existing generated scratch credential provisioning only for a ticket-bound owned local PLCSIM instance over isolated Softbus; runtime qualification is separate."),
                Capability("simulation_discovery_baseline", "conditional", "PLCSIM discovery before any instance registration; may start the Runtime Manager. Lets the next provisioning attempt in the same session, project and PLC, within five minutes, exclude only the single exact all-zero Runtime Manager entry from the same process."),
                Capability("runtime_values", "conditional", "Separate PLCSIM Advanced V8 adapter provides typed values and bounded test scenarios; installed runtime license and compatible CPU/program are required."),
                Capability("physical_plc", "conditional", "Online compare, station upload and download to a real PLC are refused unless the Host was started with --physical-plc-online (off by default; plc_physical_* tools), and are not qualified on physical hardware. Runtime value writes, forces and CPU mode control are not exposed."),
                Capability("physical_drive", "conditional", "Online parameter reads and writes, online activation, RAM-to-ROM, drive download and parameter upload of a real SINAMICS drive are refused unless the Host was started with --physical-drive-online (off by default; drive_online_* tools), and are not qualified on physical hardware. Safety Integrated parameters, factory reset and drive security settings are not exposed."));
        }

        private static JObject Capability(string name, string status, string reason) => new JObject { ["name"] = name, ["status"] = status, ["reason"] = reason };

        private JObject Discover()
        {
            var processes = new JArray();
            foreach (var process in PortalProcesses.Discover(includeSessions: true))
            {
                var row = new JObject { ["processId"] = process.ProcessId, ["mode"] = process.Mode,
                    ["executablePath"] = process.ExecutablePath, ["projectPath"] = process.ProjectPath };
                AddClients(row, process.Sessions, process.SessionsUnavailable);
                processes.Add(row);
            }
            var result = Envelope();
            result["processes"] = processes;
            return result;
        }

        private JObject Attach(JObject args)
        {
            EnsureDetached();
            int id = RequiredInteger(args, "processId");
            int? waitForIdle = OpennessClientRules.WaitSeconds(args["waitForIdleSeconds"]);
            if (waitForIdle != null) WaitForIdlePortal(id, waitForIdle.Value);
            var identity = CapturedProcessIdentity.Capture(id);
            try { _portal = PortalProcesses.Attach(id); }
            catch (Exception error) { identity.Dispose(); throw AttachFailure(id, error); }
            _portalProcessIdentity = identity;
            _processId = id;
            _ownsPortal = false;
            var result = ReadSessionStatus();
            IReadOnlyList<OpennessClientRules.SessionView> sessions = null; string unavailable = null;
            try { sessions = PortalProcesses.AttachedSessions(id, out unavailable); }
            catch (Exception error) { unavailable = error.Message; }
            AddClients(result, sessions, unavailable);
            return result;
        }

        private JObject Start()
        {
            EnsureDetached();
            if (_testSuiteScopeProbe || _testSuiteQualification)
            {
                _ownedQualificationPortal = new OwnedQualificationPortal();
                _portal = _ownedQualificationPortal.Connection;
            }
            else _portal = new TiaPortal(TiaPortalMode.WithoutUserInterface);
            _ownsPortal = true;
            var processObservedAtUtc = DateTime.UtcNow;
            _processId = PortalProcesses.CurrentId(_portal);
            _portalProcessIdentity = CapturedProcessIdentity.Capture(_processId.Value, processObservedAtUtc);
            return ReadSessionStatus();
        }

        private JObject ReadSessionStatus()
        {
            var result = Envelope();
            result["attached"] = _portal != null;
            result["processId"] = _processId;
            result["ownsPortalProcess"] = _ownsPortal;
            result["disconnectBehavior"] = _ownsPortal ? "Dispose this connection. Siemens closes the headless instance when this is its last attached Openness client; process exit is not verified. Only explicitly saved scratch data is retained." : "Dispose only this Openness attachment; the user-owned TIA instance remains open.";
            if ((_testSuiteScopeProbe || _testSuiteQualification) && _ownsPortal)
                result["disconnectBehavior"] = "Dispose this connection and publicly close its exact worker-created scope-probe UI process. The qualification controller must independently verify its exit through the original retained handle.";
            result["projects"] = _portal == null ? new JArray() : new JArray(_portal.Projects.Select(p => { var info = ProjectInfo(p); info["readOnly"] = !p.IsPrimary; info["isModified"] = p.IsModified; info["lastModified"] = p.LastModified.ToString("O"); return info; }));
            result["capabilities"] = Capabilities();
            ((JArray)result["capabilities"]).Add(AdvancedParametersCapability()); // #369: gate and last probe of the non-public fallback
            // Every visible Portal and the project it holds: one Portal opens a project primary at a time, so this names
            // the lock owner when several Hosts or a user's TIA share the machine.
            try { result["portals"] = ProjectLockRules.Portals(VisiblePortals(), _processId, _ownsPortal); }
            catch (Exception error) { result["portals"] = null; result["portalsUnavailable"] = error.Message; }
            result["writerRule"] = "One Portal opens a project primary (writable) at a time; other Hosts open it readOnly or work on project_open_copy.";
            return result;
        }

        private static IEnumerable<ProjectLockRules.PortalView> VisiblePortals() => PortalProcesses.Discover()
            .Select(p => new ProjectLockRules.PortalView { ProcessId = p.ProcessId, Mode = p.Mode, ProjectPath = p.ProjectPath });

        // For a worker-owned instance: close its projects without saving (dispose discards them anyway), dispose the
        // connection, then wait on the retained process handle for the Portal to exit and report what happened. Siemens
        // ends a headless instance after its last client detaches, but not always promptly, so the wait is explicit.
        // A user-owned instance is only detached, never closed or waited on.
        private JObject Detach(JObject args = null)
        {
            bool owned = _ownsPortal && _portal != null;
            int waitSeconds = args?.Value<int?>("waitForExitSeconds") ?? 30;
            if (waitSeconds < 0 || waitSeconds > 300) throw new BridgeException("InvalidRequest", "waitForExitSeconds must be 0..300.");
            bool terminate = args?.Value<bool?>("terminateOwnedIfRunning") == true;
            int? pid = _processId;
            var identity = owned ? _portalProcessIdentity : null;
            var closed = new JArray(); var closeFailures = new JArray();
            bool portalDisposed = false;
            // A Portal TIA has already disposed (natively after a worker exception thrown from a download callback, 26 November
            // 2026) refuses every access; detach must still end the session, or tia_start stays refused with AlreadyAttached.
            if (owned && _ownedQualificationPortal == null)
                try
                {
                    foreach (var project in _portal.Projects.ToArray())
                    {
                        string name = project.Name; bool modified = project.IsModified;
                        try { project.Close(); closed.Add(new JObject { ["name"] = name, ["unsavedEditsDiscarded"] = modified }); }
                        catch (Exception error) { closeFailures.Add(new JObject { ["name"] = name, ["error"] = error.Message }); }
                    }
                }
                catch (EngineeringObjectDisposedException) { portalDisposed = true; }
            if (owned) _portalProcessIdentity = null; // kept for the wait below; DetachPortalConnection would dispose it
            portalDisposed |= DetachPortalConnection();
            var result = ReadSessionStatus();
            if (portalDisposed) result["portalDisposed"] = true;
            result["disposedOwnedPortalConnection"] = owned;
            result["portalProcessId"] = pid;
            result["projectsClosed"] = closed;
            if (closeFailures.Count > 0) result["projectCloseFailures"] = closeFailures;
            result["plcsimRegistrations"] = RegisteredSimulationInstancesAfterDetach();
            if (!owned) { result["processExitVerified"] = false; result["processExited"] = null; return result; }
            try
            {
                bool? exited = identity?.WaitForExit(waitSeconds * 1000);
                bool terminated = false;
                if (exited == false && terminate) { terminated = identity.Terminate(30000); exited = terminated; }
                result["processExited"] = exited;
                result["processExitVerified"] = exited == true;
                result["terminated"] = terminated;
                if (exited == false) result["remediation"] = "The owned Portal (PID " + pid + ") is still running after " + waitSeconds + " s. Call tia_detach again only after tia_start in a new session, or pass terminateOwnedIfRunning:true next time; it never touches a user-owned TIA.";
                if (exited == null) result["remediation"] = "The owned Portal's process identity was not captured, so its exit could not be observed.";
            }
            finally { identity?.Dispose(); }
            return result;
        }

        public void Dispose()
        {
            try { DetachPortalConnection(); }
            finally { _simulationRuntimeLifetime.Dispose(); }
        }

        // Returns true when a step found the Portal already disposed; the session is cleared either way.
        private bool DetachPortalConnection()
        {
            bool disposed = false;
            void Release(Action step)
            {
                try { step(); }
                catch (EngineeringObjectDisposedException) { disposed = true; }
            }
            Release(TranslationRelease);
            Release(TestSuiteRelease);
            Release(SharedMutationRelease);
            Release(WatchRelease);
            _watchEpoch = Guid.NewGuid().ToString("N");
            Release(CloseManagedLibraries);
            _projectIndexes.Invalidate("dispose");
            _indexRequests.Clear();
            Release(ReleaseResolvedChanges);
            var portal = _portal;
            var ownedQualificationPortal = _ownedQualificationPortal;
            var processIdentity = _portalProcessIdentity;
            _portalProcessIdentity = null;
            _ownedQualificationPortal = null;
            _portal = null;
            _ownsPortal = false;
            _processId = null;
            _scratchProject = null;
            // Dispose detaches from externally owned instances. Do not call Project.Close or Process.Kill.
            try
            {
                if (ownedQualificationPortal != null) ownedQualificationPortal.Dispose();
                else portal?.Dispose();
            }
            catch (EngineeringObjectDisposedException) { disposed = true; }
            finally { processIdentity?.Dispose(); }
            return disposed;
        }

        private JObject Inventory(JObject args)
        {
            var project = SelectProject(args);
            int max = Limit(args, 500);
            var budget = new ScanBudget(max);
            var hardware = new JArray();
            var plcs = new JArray();
            var blocks = new JArray();
            var warnings = new JArray();
            var filter = new SoftwareObjectFilter(args.Value<string>("groupPath"), args.Value<string>("namePrefix"));
            bool includeHardware = args.Value<bool?>("includeHardware") ?? true;
            bool includeBlocks = args.Value<bool?>("includeBlocks") ?? true;
            bool compact = args.Value<bool?>("compact") == true;
            string projectBase = "/projects/" + Segment(project.Name) + "/";
            int omittedHardware = 0;
            // Filtered results take maxItems only for matches; the walk has its own bound so later stations are reached.
            // blockOffset (internal, used by block_export): skip that many matching blocks in walk order, so a caller can page past maxItems.
            int blocksToSkip = args.Value<int?>("blockOffset") ?? 0;
            if (blocksToSkip < 0 || blocksToSkip > MemberWalkLimit) throw new BridgeException("InvalidRequest", "blockOffset must be between 0 and " + MemberWalkLimit + ".");
            var walk = filter.Active || !includeHardware || !includeBlocks || compact || blocksToSkip > 0 ? new ScanBudget(MemberWalkLimit) : budget;
            foreach (var entry in DeviceItems(project, walk))
            {
                var item = entry.Item;
                var info = new JObject { ["path"] = entry.Path, ["name"] = item.Name,
                    ["positionNumber"] = item.PositionNumber, ["classification"] = item.Classification.ToString(),
                    ["typeIdentifier"] = item.TypeIdentifier };
                try
                {
                    info["addresses"] = new JArray(item.Addresses.Take(100).Select(a => new JObject { ["ioType"] = a.IoType.ToString(), ["startAddress"] = a.StartAddress,
                        ["length"] = a.Length, ["lengthUnit"] = "bits", ["byteSpan"] = TiaMcp.Analysis.OfflineEvidence.IoBitLengthToByteLength(a.Length) }));
                    if (item.Addresses.Count > 100) { budget.Truncated = true; warnings.Add("Address list bounded to 100 entries for " + entry.Path); }
                }
                catch (Exception ex) { warnings.Add("Addresses unavailable at " + entry.Path + ": " + ex.Message); }
                if (includeHardware && compact)
                {
                    // Compact rows: module identity and its I/O ranges; containers without either are counted, not listed.
                    var ranges = new JArray((info["addresses"] as JArray ?? new JArray()).Where(a => (int)a["startAddress"] >= 0)
                        .Select(a => new JObject { ["io"] = (string)a["ioType"], ["start"] = a["startAddress"], ["bytes"] = a["byteSpan"] }));
                    if (ranges.Count == 0 && string.IsNullOrEmpty(item.TypeIdentifier)) omittedHardware++;
                    else if (budget.Take())
                    {
                        var brief = new JObject { ["path"] = entry.Path.StartsWith(projectBase, StringComparison.Ordinal) ? entry.Path.Substring(projectBase.Length) : entry.Path, ["name"] = item.Name };
                        if (!string.IsNullOrEmpty(item.TypeIdentifier)) brief["typeIdentifier"] = item.TypeIdentifier;
                        if (ranges.Count > 0) brief["addresses"] = ranges;
                        hardware.Add(brief);
                    }
                }
                else if (includeHardware && (walk == budget || budget.Take())) hardware.Add(info);
                PlcSoftware software;
                try { software = item.GetService<SoftwareContainer>()?.Software as PlcSoftware; }
                catch (Exception ex) { warnings.Add("Software unavailable at " + entry.Path + ": " + ex.Message); continue; }
                if (software == null) continue;
                string plcPath = entry.Path + "/plc/" + Segment(software.Name);
                plcs.Add(new JObject { ["path"] = plcPath, ["name"] = software.Name, ["hardwarePath"] = entry.Path });
                if (!includeBlocks) continue;
                foreach (var block in AllBlocks(new PlcSelection { Project = project, Software = software, Path = plcPath }, walk))
                {
                    if (!filter.Matches(block.Path, block.Item.Name)) continue;
                    if (blocksToSkip > 0) { blocksToSkip--; continue; }
                    if (walk != budget && !budget.Take()) break;
                    var row = BlockInfo(block, plcPath, BatchedAttributeReads.Block(block.Item));
                    if (compact)
                    {
                        // Relative to plcPath + "/blocks/"; the usual flag values are left out.
                        string blockBase = plcPath + "/blocks/";
                        if (block.Path.StartsWith(blockBase, StringComparison.Ordinal)) row["path"] = block.Path.Substring(blockBase.Length);
                        // The PLC is its index in plcs instead of a repeated path.
                        row.Remove("plcPath");
                        row["plc"] = plcs.Count - 1;
                        if ((bool)row["isConsistent"]) row.Remove("isConsistent");
                        if (!(bool)row["isKnowHowProtected"]) row.Remove("isKnowHowProtected");
                    }
                    blocks.Add(row);
                }
            }
            var result = Envelope();
            result["project"] = ProjectInfo(project);
            result["hardware"] = hardware;
            result["plcs"] = plcs;
            result["blocks"] = blocks;
            result["warnings"] = warnings;
            if (compact) result["compact"] = new JObject { ["hardwarePathBase"] = projectBase, ["blockPathBase"] = "plcPath + \"/blocks/\"",
                ["omittedHardwareRows"] = omittedHardware,
                ["note"] = "Hardware rows without a type identifier and without I/O addresses are counted, not listed; diagnosis addresses are left out. Block rows name their PLC by its index in plcs, and omit isConsistent when true and isKnowHowProtected when false." };
            if (walk != budget) result["filter"] = new JObject { ["groupPath"] = filter.GroupPath, ["namePrefix"] = filter.NamePrefix, ["includeHardware"] = includeHardware, ["includeBlocks"] = includeBlocks,
                ["matchedBlocks"] = blocks.Count, ["walkLimit"] = MemberWalkLimit, ["walkTruncated"] = walk.Truncated };
            result["completeness"] = new JObject { ["complete"] = false, ["scopeComplete"] = !budget.Truncated && !walk.Truncated && warnings.Count == 0,
                ["truncated"] = budget.Truncated || walk.Truncated, ["maxItems"] = max, ["visitedItems"] = walk.Used,
                ["scope"] = "Device items, configured address ranges and exposed program blocks including units/system groups; no online data.",
                ["meaning"] = "complete is always false here: an inventory never covers the project content listed under gaps. scopeComplete is the answer for this call: true when every item in scope was listed, with no truncation and no warnings.",
                ["gaps"] = new JArray("Use software_inspect for tags and PLC data types", "Use hardware_inspect for exposed channel details", "Use technology_read for TO parameters", "Use safety_inspect for safety administration", "Library internals", "No transactional snapshot or project revision token") };
            return result;
        }

        private JObject BlockRead(JObject args)
        {
            string render = args.Value<string>("render");
            if (render != null && render != "text") throw new BridgeException("InvalidRequest", "render accepts only text.");
            if (render != null && args.Value<string>("format") != null) throw new BridgeException("InvalidRequest", "render=text reads the native XML export; it cannot be combined with format.");
            args = AbsoluteBlockPaths(args);
            if (args["blockPaths"] != null) return BlockReadBatch(args, render);
            try
            {
                if (args.Value<string>("format") != null) return FormatRead(args, "block", "blockPath", "blockName");
                // includeXml=false: the caller reads the artifact itself, so the export is not sent over the pipe a second time.
                return ExportBlock(SelectBlock(args), render, args.Value<string>("culture"), args.Value<bool?>("includeXml") ?? true, ArtifactDirectory(args));
            }
            catch (BridgeException error) when ((error.Code == "ObjectNotFound" || error.Code == "BlockNotFound") && !string.IsNullOrWhiteSpace(args.Value<string>("blockPath")))
            { throw BlockPathNotFound(args, error.Code); }
        }

        private JObject ExportBlock(BlockSelection selected, string render, string culture, bool includeXml, string directory)
        {
            if (selected.Block.Item.IsKnowHowProtected) throw new BridgeException("ProtectedObject", "The selected block is know-how protected.");
            string destination = Path.Combine(directory, "block-" + Guid.NewGuid().ToString("N") + ".xml");
            if (File.Exists(destination)) throw new BridgeException("ArtifactExists", "Refusing to overwrite an existing export.");
            try { selected.Block.Item.Export(new FileInfo(destination), ExportOptions.WithDefaults); }
            catch (EngineeringException ex) when (!selected.Block.Item.IsConsistent)
            {
                // #215: an inconsistent block may refuse XML export; textual languages still have a generated-source route.
                string language = selected.Block.Item.ProgrammingLanguage.ToString();
                bool source = selected.Block.Item is DataBlock || language == "SCL" || language == "STL";
                throw new BridgeException("BlockExportUnavailable", "TIA did not export the inconsistent block as XML: " + ex.Message +
                    (source ? " Read its generated source with block_read format=generatedSource; that does not change it."
                        : " Read it as a SIMATIC SD document with block_read format=simaticSd (it keeps the unresolved operands and does not change the block), and compile with plc_compile to list unresolved symbols."),
                    new JObject { ["blockConsistent"] = false, ["programmingLanguage"] = language, ["generatedSourceAvailable"] = source, ["simaticSdAvailable"] = true,
                        // Natively observed on 14 November 2026: ExportAsDocuments exports an inconsistent LAD block, unresolved global operand included.
                        ["fallback"] = source ? new JObject { ["tool"] = "block_read", ["format"] = "generatedSource" } : new JObject { ["tool"] = "block_read", ["format"] = "simaticSd" },
                        ["diagnose"] = new JObject { ["tool"] = "change_prepare", ["kind"] = "plc_compile" } });
            }
            var file = new FileInfo(destination);
            var result = Envelope();
            result["project"] = ProjectInfo(selected.Project);
            result["block"] = BlockInfo(selected.Block, selected.PlcPath, BatchedAttributeReads.Block(selected.Block.Item));
            result["artifact"] = FileArtifact(file);
            // Large XML stays on disk, and can be read independently of MCP response limits.
            bool inlineXml = includeXml && file.Length <= 512 * 1024;
            if (inlineXml) result["xml"] = File.ReadAllText(destination);
            result["completeness"] = new JObject { ["complete"] = true, ["scope"] = "Native block XML export", ["xmlIncluded"] = inlineXml,
                ["note"] = "Native XML is retained unchanged. No normalized semantic model or revision guarantee is implied." };
            if (render == "text")
            {
                // The export is the result; a text rendering that fails must not lose it.
                try { AddNetworkText(result, ExportedXml.Load(destination), culture, Path.ChangeExtension(destination, ".txt")); }
                catch (Exception ex) when (ex is System.Xml.XmlException || ex is BridgeException { Code: "ExportedXmlTooDeep" } || ex is InvalidOperationException || ex is IOException)
                { result["textUnavailable"] = new JObject { ["reason"] = ex.Message, ["read"] = "artifact.path holds the complete native XML" }; }
            }
            return result;
        }

        // A reading aid next to the unchanged native XML: each network as text, LAD/FBD logic as statements; for a block without
        // networks (a DB) its declared interface. textPath, when given, receives the complete text; the response keeps it bounded.
        private static void AddNetworkText(JObject result, System.Xml.Linq.XDocument document, string culture, string textPath = null)
        {
            var rendered = GraphicalNetworkText.Describe(document, culture, out string complete);
            if (textPath != null && complete != null)
            {
                File.WriteAllText(textPath, complete, new System.Text.UTF8Encoding(false));
                result["textArtifact"] = FileArtifact(new FileInfo(textPath), "text/plain");
            }
            foreach (var field in rendered.Properties()) result[field.Name] = field.Value;
        }

        private JObject XrefQuery(JObject args)
        {
            CrossReferenceService service;
            string target;
            Project project;
            bool blockTarget = !string.IsNullOrWhiteSpace(args.Value<string>("blockPath")) || !string.IsNullOrWhiteSpace(args.Value<string>("blockName"));
            if (blockTarget)
            {
                var block = SelectBlock(args);
                project = block.Project;
                target = block.Block.Path;
                service = block.Block.Item.GetService<CrossReferenceService>();
            }
            else
            {
                var plc = SelectPlc(args);
                project = plc.Project;
                target = plc.Path;
                service = plc.Software.GetService<CrossReferenceService>();
            }
            if (service == null) throw new BridgeException("UnsupportedCapability", "CrossReferenceService is unavailable for this target.");
            int max = Limit(args, 500);
            var budget = new ScanBudget(max);
            var rows = new JArray();
            string memberPath = args.Value<string>("memberPath");
            bool referencedOnly = CrossReferenceMemberFilter.ReferencedSourcesOnly(XrefReferenceFilter, memberPath != null);
            var native = service.GetCrossReferences(referencedOnly ? CrossReferenceFilter.ObjectsWithReferences : CrossReferenceFilter.AllObjects);
            var result = Envelope();
            if (memberPath != null)
            {
                // Only matching locations take result budget; the walk itself has a separate, larger bound.
                var filter = new CrossReferenceMemberFilter(memberPath);
                ScanBudget walk;
                JObject counts;
                MemberWalkCoverage coverage;
                string nativeFilter = referencedOnly ? "ObjectsWithReferences" : "AllObjects";
                while (true)
                {
                    walk = new ScanBudget(MemberWalkLimit);
                    counts = new JObject { ["exact"] = 0, ["indirect"] = 0, ["wholeArray"] = 0, ["container"] = 0 };
                    coverage = new MemberWalkCoverage();
                    AddMemberSources(native.Sources, null, filter, rows, budget, walk, counts, coverage, 0, blockTarget);
                    if (!CrossReferenceMemberFilter.RepeatWithAllObjects(referencedOnly, coverage.MemberSources, budget.Truncated || walk.Truncated)) break;
                    referencedOnly = false;
                    nativeFilter = "AllObjects, after ObjectsWithReferences returned no source of the member";
                    rows.Clear();
                    budget = new ScanBudget(max);
                    native = service.GetCrossReferences(CrossReferenceFilter.AllObjects);
                }
                result["memberPath"] = filter.MemberPath;
                result["matchCounts"] = counts;
                result["memberCoverage"] = "Locations are matched by TIA's referenced-as text, or when that is empty by the symbolic text of the native source (\"DB\".Bit[45]); bare source names are joined to their parent's. exact: the member, or a constant index inside the range. indirect: a variable or expression index that may hit the range. wholeArray: the array is used without an index (e.g. passed as a parameter). container: a containing structure is used as a whole. Only exact proves a use; absence of rows proves no use only when completeness.complete is true.";
                // No rows prove nothing unless the walk met a source of the member and understood every text that may concern it.
                string reason = budget.Truncated || walk.Truncated ? "truncated"
                    : coverage.UnparsedTexts > 0 ? "unparsedNativeText"
                    : coverage.MemberSources == 0 ? "memberNotSeen" : null;
                result["completeness"] = new JObject { ["complete"] = reason == null, ["truncated"] = budget.Truncated, ["walkTruncated"] = walk.Truncated,
                    ["maxItems"] = max, ["visitedItems"] = walk.Used, ["walkLimit"] = MemberWalkLimit,
                    ["memberSources"] = coverage.MemberSources, ["unparsedTexts"] = coverage.UnparsedTexts, ["nativeFilter"] = nativeFilter, ["incompleteReason"] = reason,
                    ["incompleteMeaning"] = reason == "memberNotSeen" ? "No native source names the member path. Check its spelling against block_interface; an absent member and a source shape this filter does not read look the same, so the empty result proves nothing."
                        : reason == "unparsedNativeText" ? "A native source name or referenced-as text that contains a requested member name is not a member path this filter can read; its locations may be missing."
                        : reason == "truncated" ? "The walk or the result stopped at a bound; narrow memberPath or raise maxItems." : null,
                    ["scope"] = "Native offline cross-reference results for the target filtered to locations of the requested member.",
                    ["note"] = "Indirect runtime accesses, pointer/ANY/VARIANT accesses and call-instance propagation are not resolved." };
            }
            else
            {
                AddSources(native.Sources, rows, budget, 0);
                result["completeness"] = new JObject { ["complete"] = !budget.Truncated, ["truncated"] = budget.Truncated, ["maxItems"] = max,
                    ["scope"] = "Native offline cross-reference results for the target, including child sources.",
                    ["note"] = "Rows carry TIA's native text identities (name, path, address, type); engineering objects are not resolved. Every member of the block is listed as a source, used or not, so the budget runs out early on a large DB: pass memberPath to list the users of selected members or array elements only. Indirect runtime accesses and call-instance propagation are not resolved." };
            }
            result["project"] = ProjectInfo(project);
            result["targetPath"] = target;
            result["references"] = rows;
            return result;
        }

        private const int MemberWalkLimit = 200000;

        private sealed class MemberWalkCoverage
        {
            internal int MemberSources, UnparsedTexts;
        }

        private static void AddMemberSources(IEnumerable<SourceObject> sources, string parentText, CrossReferenceMemberFilter filter, JArray rows, ScanBudget budget, ScanBudget walk, JObject counts, MemberWalkCoverage coverage, int depth, bool blockTarget)
        {
            if (depth > 64) { walk.Truncated = true; return; }
            foreach (var source in sources)
            {
                if (!walk.Take() || budget.Truncated) return;
                // Each native property is read once per object: every read is a call into TIA.
                string sourceName = source.Name;
                // The queried object is the root; V21 names its member sources with their full symbolic text ("DB".Bit[45]).
                string sourceText = CrossReferenceMemberFilter.SourceText(parentText, sourceName, out bool parsed);
                if (!parsed && filter.MayConcern(sourceName)) coverage.UnparsedTexts++;
                if (filter.Addresses(sourceText)) coverage.MemberSources++;
                // A use of the queried block itself as a whole (e.g. the DB passed as a parameter) may reach any member. The block
                // source carries its bare name; a member source listed at the top would carry quotes or an index.
                bool whole = blockTarget && depth == 0 && (sourceName ?? "").IndexOfAny(new[] { '"', '[' }) < 0;
                JArray references = null;
                foreach (var reference in source.References)
                {
                    if (!walk.Take()) return;
                    JArray locations = null;
                    foreach (var location in reference.Locations)
                    {
                        if (!walk.Take()) return;
                        string referencedAs = location.ReferencedAsName;
                        var referencedSegments = CrossReferenceMemberFilter.Parse(referencedAs ?? "");
                        if (!string.IsNullOrWhiteSpace(referencedAs) && referencedSegments == null && filter.MayConcern(referencedAs)) coverage.UnparsedTexts++; else if (filter.Addresses(referencedAs)) coverage.MemberSources++;
                        string kind = filter.MatchLocation(sourceText, referencedAs);
                        if (kind == null && whole && (referencedSegments?.Length ?? 0) <= 1) kind = "container";
                        if (kind == null) continue;
                        if (!budget.Take()) return;
                        counts[kind] = counts.Value<int>(kind) + 1;
                        if (locations == null)
                        {
                            if (references == null)
                            {
                                references = new JArray();
                                rows.Add(new JObject { ["source"] = new JObject { ["name"] = sourceName, ["path"] = source.Path, ["memberChain"] = sourceText,
                                    ["address"] = source.Address, ["typeName"] = source.TypeName }, ["references"] = references });
                            }
                            locations = new JArray();
                            references.Add(new JObject { ["name"] = reference.Name, ["path"] = reference.Path, ["device"] = reference.Device,
                                ["typeName"] = reference.TypeName, ["locations"] = locations });
                        }
                        locations.Add(new JObject { ["memberMatch"] = kind, ["access"] = location.Access.ToString(), ["address"] = location.Address,
                            ["name"] = location.Name, ["referenceLocation"] = location.ReferenceLocation, ["referenceType"] = location.ReferenceType.ToString(),
                            ["referencedAsName"] = referencedAs, ["typeName"] = location.TypeName });
                    }
                }
                AddMemberSources(source.Children, sourceText, filter, rows, budget, walk, counts, coverage, depth + 1, blockTarget);
                if (budget.Truncated || walk.Truncated) return;
            }
        }

        // Both walks read TIA's text properties only. A source with no engineering object behind it can end the TIA process when
        // its UnderlyingObject is read (TIA's own report of 3 December 2026: XRefSourceObjectBrowsable.get_UnderlyingObject,
        // ArgumentNullException, NonRecoverableException in the client; docs/verification/xref-whole-db-20261208.md), so no
        // object link is read here. WorkerSafetyGuard.VerifyCrossReferenceObjectReads keeps it that way.
        private static void AddSources(IEnumerable<SourceObject> sources, JArray rows, ScanBudget budget, int depth)
        {
            if (depth > 64) { budget.Truncated = true; return; }
            foreach (var source in sources)
            {
                if (!budget.Take()) return;
                var sourceInfo = new JObject { ["name"] = source.Name, ["path"] = source.Path, ["device"] = source.Device,
                    ["address"] = source.Address, ["typeName"] = source.TypeName };
                var references = new JArray();
                rows.Add(new JObject { ["source"] = sourceInfo, ["references"] = references });
                foreach (var reference in source.References)
                {
                    if (!budget.Take()) return;
                    var locations = new JArray();
                    references.Add(new JObject { ["name"] = reference.Name, ["path"] = reference.Path, ["device"] = reference.Device,
                        ["address"] = reference.Address, ["typeName"] = reference.TypeName, ["locations"] = locations });
                    foreach (var location in reference.Locations)
                    {
                        if (!budget.Take()) return;
                        locations.Add(new JObject { ["access"] = location.Access.ToString(), ["address"] = location.Address,
                            ["name"] = location.Name, ["referenceLocation"] = location.ReferenceLocation, ["referenceType"] = location.ReferenceType.ToString(),
                            ["referencedAsName"] = location.ReferencedAsName, ["typeName"] = location.TypeName });
                    }
                }
                AddSources(source.Children, rows, budget, depth + 1);
                if (budget.Truncated) return;
            }
        }

        // The worker's only reads of cross-reference object links (WorkerSafetyGuard.CrossReferenceObjectReadersAllowed); the analysis
        // tools, hmi_references and the library update edges ask through them. TIA's text decides first: a link is read only where TIA
        // always has an object behind it, never on a member source (see AddSources). Location.ReferencedAs is not read at all.
        // A source is asked only at the top of its walk (the queried block or type itself, or an object of a provider's top level):
        // the nested sources of a block are its members, whose names V21 may also give bare (Bit, Bit[45]).
        private static IEngineeringObject CrossReferenceSourceObject(SourceObject source, bool objectLevel) =>
            objectLevel && !CrossReferenceMemberFilter.IsMemberText(source.Name) ? source.UnderlyingObject : null;

        // A reference is asked unless its name is member, local, operand or element text. In every owned run the references were the
        // blocks that use the queried object and the types it declares, and each had an object.
        private static IEngineeringObject CrossReferenceTargetObject(ReferenceObject reference) =>
            CrossReferenceMemberFilter.IsMemberText(reference.Name) ? null : reference.UnderlyingObject;

        private JObject CatalogQuery(JObject args)
        {
            EnsureAttached();
            if (_portal.Projects.Count == 0) throw new BridgeException("ProjectRequired", "TIA hardware catalog queries require an open project. scratch_create can create an isolated project and select a CPU from its catalog.");
            string filter = args.Value<string>("filter");
            if (string.IsNullOrWhiteSpace(filter) || filter.Length > 256) throw new BridgeException("InvalidRequest", "A catalog filter of 1–256 characters is required.");
            var entries = _portal.HardwareCatalog.Find(filter);
            int max = Limit(args, 100);
            var result = Envelope();
            result["entries"] = new JArray(entries.Take(max).Select(entry => new JObject { ["typeIdentifier"] = entry.TypeIdentifier,
                ["articleNumber"] = entry.ArticleNumber, ["typeName"] = entry.TypeName, ["description"] = entry.Description,
                ["version"] = entry.Version?.ToString(), ["catalogPath"] = entry.CatalogPath,
                ["profile"] = HardwareEngineeringRules.HasProfiles(HardwareEngineeringRules.BundledProfileList, entry.TypeIdentifier) ? HardwareEngineeringRules.ProfileContract + "#" + entry.TypeIdentifier : null }));
            result["completeness"] = new JObject { ["complete"] = entries.Count <= max, ["truncated"] = entries.Count > max, ["totalMatches"] = entries.Count };
            return result;
        }

        private JObject ScratchCreate(JObject args)
        {
            EnsureAttached();
            if (!_ownsPortal || _portal.Projects.Count != 0 || _scratchProject != null)
                throw new BridgeException("ScratchIsolationRequired", "scratch_create requires an empty TIA instance explicitly started by this worker. Existing projects cannot be changed.");
            string cpuType = args.Value<string>("cpuTypeIdentifier");
            if (cpuType != null && cpuType.Length > 256) throw new BridgeException("InvalidRequest", "cpuTypeIdentifier is limited to 256 characters.");
            string artifacts = ArtifactDirectory(args);
            string name = SharedMutationScratchName();
            string runDirectory = Path.Combine(artifacts, name);
            if (Path.Combine(runDirectory, name).Length > 143)
                throw new BridgeException("ProjectPathTooLong", "TIA project directories are limited to 143 characters. Configure a shorter host --artifacts path before creating a scratch project; no project was created.");
            if (Directory.Exists(runDirectory)) throw new BridgeException("ArtifactExists", "Scratch output directory already exists.");
            Directory.CreateDirectory(runDirectory);
            var stages = new JArray();
            var result = Envelope();
            result["artifactDirectory"] = runDirectory;
            result["stages"] = stages;
            try
            {
                _scratchProject = _portal.Projects.Create(new DirectoryInfo(runDirectory), name);
                stages.Add("project_created");
                ComponentScratchLanguage(_scratchProject, result);
                // Siemens requires an open project for catalog access. Never invent an order number.
                string catalogFilter = "1511-1 PN";
                if (!string.IsNullOrWhiteSpace(cpuType))
                {
                    catalogFilter = cpuType;
                    int prefix = catalogFilter.IndexOf(':');
                    if (prefix >= 0) catalogFilter = catalogFilter.Substring(prefix + 1);
                    int version = catalogFilter.IndexOf('/');
                    if (version >= 0) catalogFilter = catalogFilter.Substring(0, version);
                }
                var candidates = _portal.HardwareCatalog.Find(catalogFilter);
                var catalogEntry = string.IsNullOrWhiteSpace(cpuType)
                    ? candidates.Where(entry => string.Equals(entry.TypeName, "CPU 1511-1 PN", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(entry => ParseVersion(entry.Version))
                        .ThenBy(entry => entry.ArticleNumber, StringComparer.Ordinal).FirstOrDefault()
                    : candidates.FirstOrDefault(entry => string.Equals(entry.TypeIdentifier, cpuType, StringComparison.Ordinal) ||
                        string.Equals(entry.TypeIdentifierNormalized, cpuType, StringComparison.Ordinal));
                if (catalogEntry == null) throw new BridgeException("CatalogItemNotFound", "No matching CPU was found in the installed catalog. Supply an exact catalog CPU type identifier on the next isolated run.");
                cpuType = catalogEntry.TypeIdentifier;
                result["selectedCpu"] = new JObject { ["typeIdentifier"] = cpuType, ["typeName"] = catalogEntry.TypeName,
                    ["articleNumber"] = catalogEntry.ArticleNumber, ["version"] = catalogEntry.Version,
                    ["selection"] = string.IsNullOrWhiteSpace(args.Value<string>("cpuTypeIdentifier")) ? "Installed standard CPU 1511-1 PN; newest available firmware across matching articles, with article number as deterministic tie-break." : "Explicit catalog identifier." };
                stages.Add("cpu_catalog_verified");
                var scratchDevice = _scratchProject.Devices.CreateWithItem(cpuType, "ScratchPLC", "ScratchStation");
                stages.Add("device_created");
                result["scratchSecurity"] = ConfigureNewScratchCpu(_scratchProject, scratchDevice, runDirectory);
                stages.Add("new_scratch_cpu_security_configured");
                var plc = SelectPlc(new JObject { ["projectName"] = _scratchProject.Name });
                string sourcePath = Path.Combine(runDirectory, "TiaMcpFixture.scl");
                File.WriteAllText(sourcePath, ScratchSource, new UTF8Encoding(true));
                var source = plc.Software.ExternalSourceGroup.ExternalSources.CreateFromFile("TiaMcpFixture", sourcePath);
                source.GenerateBlocksFromSource();
                stages.Add("scl_blocks_generated");
                var compiler = plc.Software.GetService<ICompilable>();
                if (compiler != null)
                {
                    var compilation = compiler.Compile();
                    var compileBudget = new ScanBudget(100);
                    var messages = new JArray();
                    AddCompileMessages(compilation.Messages, messages, compileBudget, 0);
                    result["compile"] = CompilationEvidenceRules.SingleTarget(new JObject { ["state"] = compilation.State.ToString(), ["errorCount"] = compilation.ErrorCount, ["warningCount"] = compilation.WarningCount,
                        ["messages"] = messages, ["messagesTruncated"] = compileBudget.Truncated }, plc.Path);
                    stages.Add("software_compiled");
                    if (!CompilationEvidenceRules.IsSuccessfulTarget((JObject)result["compile"])) throw new BridgeException("CompileFailed", "Scratch source generated, but the PLC software compile reported errors or incomplete diagnostic evidence.");
                }
                else throw new BridgeException("UnsupportedCapability", "The scratch PLC has no supported compiler service.");
                _scratchProject.Save();
                stages.Add("project_saved");
                var exports = new JArray();
                result["exports"] = exports;
                var fixtureNames = new HashSet<string>(new[] { "Main", "TiaMcp_IsEnabled", "TiaMcp_EnableGate", "TiaMcp_EnableGate_DB" }, StringComparer.Ordinal);
                result["exportScope"] = "Only the four fixed standard source fixtures; generated safety/system blocks are not exported.";
                foreach (var block in Blocks(plc.Software.BlockGroup, plc.Path + "/blocks", new ScanBudget(1000)).Where(block => fixtureNames.Contains(block.Item.Name)))
                {
                    string path = Path.Combine(runDirectory, "block-" + Guid.NewGuid().ToString("N") + ".xml");
                    block.Item.Export(new FileInfo(path), ExportOptions.WithDefaults);
                    exports.Add(new JObject { ["block"] = BlockInfo(block, plc.Path), ["artifact"] = FileArtifact(new FileInfo(path)) });
                }
                stages.Add("blocks_exported");
                result["completed"] = true;
            }
            catch (Exception ex)
            {
                // Keep partial scratch artifacts and report exactly what completed; never retry a write here.
                result["completed"] = false;
                result["failure"] = new JObject { ["code"] = (ex as BridgeException)?.Code ?? "EngineeringError", ["exceptionType"] = ex.GetType().FullName, ["message"] = ex.Message };
                result["recovery"] = "Partial scratch state remains while this worker-owned session is connected. Saved artifacts were retained; unsaved project edits can be lost on disconnect. This operation is not automatically retried.";
                if (_scratchProject != null) result["project"] = ProjectInfo(_scratchProject);
                throw new BridgeException((ex as BridgeException)?.Code ?? "EngineeringError", "Scratch feasibility did not complete: " + ex.Message, result);
            }
            if (_scratchProject != null) result["project"] = ProjectInfo(_scratchProject);
            result["attemptedCoverage"] = new JArray("One installed CPU", "Fixed standard SCL FC, FB, instance DB and cyclic Main OB call", "Software compile", "Native block XML exports");
            result["unverified"] = new JArray("KOP/LAD", "FUP/FBD", "AWL/STL", "Safety", "PLCSIM download and execution");
            return result;
        }

        // An OB with an empty TEMP interface must use optimized access. A standard OB requires
        // its legacy start-information interface (20 bytes) even when our code does not use it.
        private const string ScratchSource = "FUNCTION \"TiaMcp_IsEnabled\" : Bool\r\nVERSION : 0.1\r\nVAR_INPUT\r\n    Enable : Bool;\r\nEND_VAR\r\nBEGIN\r\n    #TiaMcp_IsEnabled := #Enable;\r\nEND_FUNCTION\r\n\r\nFUNCTION_BLOCK \"TiaMcp_EnableGate\"\r\n{ S7_Optimized_Access := 'TRUE' }\r\nVERSION : 0.1\r\nVAR_INPUT\r\n    Enable : Bool;\r\nEND_VAR\r\nVAR_OUTPUT\r\n    Active : Bool;\r\nEND_VAR\r\nBEGIN\r\n    #Active := \"TiaMcp_IsEnabled\"(Enable := #Enable);\r\nEND_FUNCTION_BLOCK\r\n\r\nDATA_BLOCK \"TiaMcp_EnableGate_DB\"\r\n{ S7_Optimized_Access := 'TRUE' }\r\nVERSION : 0.1\r\n\"TiaMcp_EnableGate\"\r\nBEGIN\r\nEND_DATA_BLOCK\r\n\r\nORGANIZATION_BLOCK \"Main\"\r\n{ S7_Optimized_Access := 'TRUE' }\r\nVERSION : 0.1\r\nBEGIN\r\n    \"TiaMcp_EnableGate_DB\"(Enable := TRUE);\r\nEND_ORGANIZATION_BLOCK\r\n";

        private static void AddCompileMessages(IEnumerable<CompilerResultMessage> input, JArray output, ScanBudget budget, int depth)
        {
            if (depth > 64) { budget.Truncated = true; return; }
            foreach (var message in input)
            {
                if (!budget.Take()) return;
                output.Add(new JObject { ["description"] = message.Description, ["path"] = message.Path, ["state"] = message.State.ToString(), ["depth"] = depth });
                AddCompileMessages(message.Messages, output, budget, depth + 1);
                if (budget.Truncated) return;
            }
        }

        private Project SelectProject(JObject args)
        {
            EnsureAttached();
            return SelectProject(_portal, args);
        }

        // Inside a batch change the PLC is selected once per plcPath (OpennessSession.BatchLookups.cs).
        private PlcSelection SelectPlc(JObject args) => CachedPlcSelection(SelectProject(args), args);

        private BlockSelection SelectBlock(JObject args)
        {
            return CanonicalSelectBlock(args);
        }

        private static JObject ProjectInfo(Project project) => new JObject { ["name"] = project.Name, ["path"] = project.Path?.FullName };
        private JObject Envelope() => new JObject { ["origin"] = "TIA Portal V21 Openness/offline", ["observedAtUtc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), ["processId"] = _processId };
        private static Version ParseVersion(string version)
        {
            Version parsed;
            return Version.TryParse((version ?? "").TrimStart('V', 'v'), out parsed) ? parsed : new Version(0, 0);
        }
        private void EnsureAttached() { if (_portal == null) throw new BridgeException("NotAttached", "Attach to or explicitly start a TIA V21 instance first.", new JObject { ["remediation"] = "Call tia_start (a new owned instance) or tia_attach (a running TIA), then repeat the call." }); }
        private void EnsureDetached() { if (_portal != null) throw new BridgeException("AlreadyAttached", "Detach the current session before attaching to or starting another instance."); }

        private static string ArtifactDirectory(JObject args)
        {
            string path = args.Value<string>("artifactDirectory");
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) throw new BridgeException("InvalidRequest", "An absolute artifactDirectory on the TIA host is required.");
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(path);
            return path;
        }

        private sealed class BlockSelection { internal Project Project; internal string PlcPath; internal BlockEntry Block; }
    }
}
