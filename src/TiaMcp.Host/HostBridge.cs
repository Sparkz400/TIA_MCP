using TiaMcp.Core;

namespace TiaMcp.Host;

/// <summary>The engineering worker and the bridge chain the MCP server uses, built once from the Host options so the routine
/// verb (--routine) launches the same worker with the same gates (--physical-plc-online, library and fingerprint options) and
/// routes calls through the same physical-online gate, credential and watch-table layers.</summary>
internal static class HostBridge
{
    internal static List<string> WorkerArguments(HostOptions options)
    {
        var workerArguments = new List<string>();
        // The V19 adapter takes no V21 worker options (HostOptions refuses the qualification and library ones for it).
        if (options.TiaVersion == 21 && options.SimulatorApiDirectory is not null) workerArguments.AddRange(["--sim-api-dir", options.SimulatorApiDirectory]);
        if (options.ComponentQualification) workerArguments.Add("--component-qualification");
        if (options.TiaVersion == 21 && options.PhysicalPlcOnline) workerArguments.Add("--physical-plc-online");
        if (options.TiaVersion == 21 && options.PhysicalDriveOnline) workerArguments.Add("--physical-drive-online");
        if (options.TiaVersion == 21 && options.NonPublicComposition) workerArguments.Add("--enable-non-public-composition");
        if (options.TestSuiteScopeProbe) workerArguments.Add("--testsuite-scope-probe");
        if (options.TranslationQualification) workerArguments.Add("--translation-qualification");
        if (options.HmiTextListQualificationProfile is { } profile) workerArguments.AddRange(["--hmi-text-list-qualification", profile]);
        if (options.HmiChangeQualificationProfile is { } changeProfile) workerArguments.AddRange(["--hmi-change-qualification", changeProfile]);
        if (options.TiaVersion == 21 && options.LibraryIntegrateApply) workerArguments.Add("--enable-library-integrate-apply");
        if (options.TiaVersion == 21 && options.FingerprintReuse) workerArguments.Add("--enable-fingerprint-reuse");
        if (options.TiaVersion == 21 && options.SessionArchiveReuse) workerArguments.Add("--enable-session-archive");
        if (options.TiaVersion == 21 && options.XrefReferenceFilter) workerArguments.Add("--enable-xref-reference-filter");
#if TESTSUITE_QUALIFICATION
        if (options.TestSuiteQualification) workerArguments.Add("--testsuite-qualification");
#endif
        return workerArguments;
    }

    internal static BridgeClient Create(HostOptions options) =>
        new(new BridgeOptions(options.WorkerPath, options.ApiDirectory, options.TimeoutSeconds, WorkerArguments(options),
            Disabled: options.NoNativeWorkers, QueueTimeoutSeconds: options.QueueTimeoutSeconds, LongTimeoutSeconds: options.LongTimeoutSeconds));

    // The physical-online gate is the outermost layer: an operation that reaches a real PLC is refused before any other layer sees it.
    // The non-public composition gate (#369) follows it: a drive call asking for the AdvancedParameters fallback is refused without --enable-non-public-composition.
    internal static IBridgeClient Engineering(BridgeClient bridge, HostOptions options)
    {
        IBridgeClient native = new CredentialRoute(options.WatchQualificationPoint is null ? bridge : new WatchQualificationBridge(bridge, options));
        return new PhysicalOnlineBridge(new NonPublicCompositionBridge(new TiaMcp.Core.WatchTables.WatchTableDispatcher(native, options.ArtifactsDirectory,
            allowUnqualifiedDocumentEdits: options.WatchQualificationPoint is not null, allowComponentQualification: options.ComponentQualification,
            queueTimeout: TimeSpan.FromSeconds(options.QueueTimeoutSeconds ?? options.TimeoutSeconds)), options), options);
    }
}
