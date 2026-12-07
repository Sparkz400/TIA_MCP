using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TiaMcp.Core;
using TiaMcp.Host;

try
{
    if (args.Length > 0 && args[0] == "--credential-store") return CredentialCommand.Run(args[1..]);
    if (args.Length > 0 && args[0] == "--ua-identity-store") return UaClientIdentityCommand.Run(args[1..]);
    if (args.Length > 0 && args[0].StartsWith("--session-relay-", StringComparison.Ordinal))
        return await SessionRelay.RunAsync(args);
    var options = TiaMcp.Host.HostOptions.Parse(args);
    var registration = options.NoNativeWorkers ? null : OpennessRegistration.Inspect(options.WorkerPath, options.TiaVersion);
    if (options.CheckOpennessRegistration)
    {
        Console.WriteLine(JsonSerializer.Serialize(registration, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        return registration?.Status == "registered" ? 0 : 2;
    }
    if (registration is { Status: not "registered" })
        Console.Error.WriteLine($"OpennessRegistration [{registration.Status}]: {registration.Message}");
    var workerArguments = new List<string>();
    // The V19 adapter takes no V21 worker options (HostOptions refuses the qualification and library ones for it).
    if (options.TiaVersion == 21 && options.SimulatorApiDirectory is not null) workerArguments.AddRange(["--sim-api-dir", options.SimulatorApiDirectory]);
    if (options.ComponentQualification) workerArguments.Add("--component-qualification");
    if (options.TiaVersion == 21 && options.PhysicalPlcOnline) workerArguments.Add("--physical-plc-online");
    if (options.TestSuiteScopeProbe) workerArguments.Add("--testsuite-scope-probe");
    if (options.TranslationQualification) workerArguments.Add("--translation-qualification");
    if (options.HmiTextListQualificationProfile is { } profile) workerArguments.AddRange(["--hmi-text-list-qualification", profile]);
    if (options.HmiChangeQualificationProfile is { } changeProfile) workerArguments.AddRange(["--hmi-change-qualification", changeProfile]);
    if (options.TiaVersion == 21 && options.LibraryIntegrateApply) workerArguments.Add("--enable-library-integrate-apply");
    if (options.TiaVersion == 21 && options.FingerprintReuse) workerArguments.Add("--enable-fingerprint-reuse");
#if TESTSUITE_QUALIFICATION
    if (options.TestSuiteQualification) workerArguments.Add("--testsuite-qualification");
#endif
    var bridge = new BridgeClient(new BridgeOptions(options.WorkerPath, options.ApiDirectory, options.TimeoutSeconds,
        workerArguments, Disabled: options.NoNativeWorkers, QueueTimeoutSeconds: options.QueueTimeoutSeconds, LongTimeoutSeconds: options.LongTimeoutSeconds));
    var simulator = new SimulatorClient(options);
    try
    {
        if (options.Diagnose)
        {
            var info = await bridge.CallAsync("bridge_info");
            var discovery = await bridge.CallAsync("discover");
            Console.WriteLine(JsonSerializer.Serialize(new { bridge = info, discovery, opennessRegistration = registration }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        }
        else
        {
            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
            var clientLogging = new ClientLogging();
            builder.Logging.AddProvider(clientLogging);
            builder.Services.AddSingleton(options);
            BuildIdentity.Capture(options.WorkerPath, options.SimulatorWorkerPath);
            if (options.ChangeArchiveRetentionDays is int retentionDays)
            {
                // Off the startup path: listing and deleting large archives must not delay the MCP handshake.
                string changes = Path.Combine(options.ArtifactsDirectory, "changes");
                _ = Task.Run(() =>
                {
                    try
                    {
                        var pruned = TiaMcp.Core.Engineering.ChangeArchiveRetention.Prune(changes, retentionDays, DateTime.UtcNow);
                        Console.Error.WriteLine($"ChangeArchiveRetention: deleted {pruned.Pruned.Count} recovery archive(s), {pruned.PrunedBytes / (1024 * 1024)} MiB, of applied changes older than {retentionDays} days; kept {pruned.Kept}; errors {pruned.Errors.Count}.");
                        foreach (var error in pruned.Errors) Console.Error.WriteLine("ChangeArchiveRetention: " + error);
                    }
                    catch (Exception error) { Console.Error.WriteLine("ChangeArchiveRetention failed: " + error.Message); }
                });
            }
            if (options.AddInHandoff) builder.Services.AddHostedService<AddInHandoffService>();
            builder.Services.AddSingleton<TiaMcp.Core.Inventory.InventoryStore>();
            builder.Services.AddSingleton<PhysicalRuntimeSessions>();
            builder.Services.AddSingleton<UnifiedRuntimeSessions>();
            builder.Services.AddSingleton<OpcUaRuntimeSessions>();
            builder.Services.AddSingleton(services => new RuntimeCaptures(services.GetRequiredService<PhysicalRuntimeSessions>(), options, TimeProvider.System, simulator.Bridge));
            builder.Services.AddSingleton<TiaMcp.Core.Inventory.IInventoryIdentityFactory, TiaMcp.Core.Inventory.SiemensWebIdentityFactory>();
            IBridgeClient native = new CredentialRoute(options.WatchQualificationPoint is null ? bridge : new WatchQualificationBridge(bridge, options));
            builder.Services.AddSingleton<IBridgeClient>(new TiaMcp.Core.WatchTables.WatchTableDispatcher(native, options.ArtifactsDirectory,
                allowUnqualifiedDocumentEdits: options.WatchQualificationPoint is not null, allowComponentQualification: options.ComponentQualification,
                queueTimeout: TimeSpan.FromSeconds(options.QueueTimeoutSeconds ?? options.TimeoutSeconds)));
            builder.Services.AddSingleton(simulator);
            builder.Services.AddSingleton<PlcsimTargets>();
            builder.Services.PostConfigure<ModelContextProtocol.Server.McpServerOptions>(server => ToolSurface.Apply(server, options));
            var mcp = builder.Services.AddMcpServer(server => server.ServerInstructions = AuthenticationInstructions.Text + TiaVersionSurface.Instructions(options) +
                (options.NoNativeWorkers ? "\nThis Host has native workers disabled. Use supplied-document workflows; native engineering and simulator calls return NativeWorkersDisabled without launching a worker. Network inventory, runtime Web API and OPC UA tools remain separate and require an explicitly selected endpoint and authentication/trust prerequisites." : "") +
                (options.Toolsets is { } toolsets ? "\nThis Host advertises only the base tools and the toolsets " + string.Join(", ", toolsets.Order(StringComparer.Ordinal)) + ". Other tools are hidden; a user restarts the Host with a wider --toolsets value (or --toolsets all) to use them." : ""))
                .WithStdioServerTransport().WithPrompts<TiaPrompts>().WithRequestFilters(ToolSurface.Configure).WithTools<TiaTools>().WithTools<ArtifactTools>().WithTools<LibraryPackageTools>().WithTools<SimulatorTools>()
                .WithTools<TranslationTools>()
                .WithTools<TranslationNativeTools>()
                .WithTools<OpcUaTools>()
                .WithTools<UnifiedRuntimeTools>()
                .WithTools<VciTools>()
                .WithTools<GraphTools>()
    .WithTools<AutomationMlTools>()
                .WithTools<SoftwareUnitTools>()
                .WithTools<ConnectionTools>()
                .WithTools<CompositeEngineeringTools>()
                .WithTools<HmiComponentTools>()
                .WithTools<DbSnapshotTools>()
            .WithTools<SafetyEvidenceTools>()
                .WithTools<DriveProfileTools>()
                .WithTools<TechnologyProfileTools>()
                .WithTools<AccessTools>()
                .WithTools<RuntimeHandoffTools>()
                .WithTools<PublicCertificateTools>()
                .WithTools<WebApplicationTools>()
                .WithTools<DeviceInventoryTools>()
                .WithTools<PhysicalRuntimeTools>()
                .WithTools<OpcUaRuntimeTools>()
                .WithTools<OpcUaSubscriptionTools>()
                .WithTools<RuntimeCaptureTools>()
                .WithTools<WatchMonitorTools>()
                .WithTools<AddInSelectionTools>()
                .WithTools<MultiuserTools>()
                .WithTools<TeamcenterTools>()
                .WithTools<ReviewRecordTools>()
                .WithResources<ProjectExplorerResources>().WithRequestFilters(ProjectExplorerResources.Configure)
                .WithResources<TiaResources>().WithResources<ContractResources>().WithResources<OutputSchemaResources>().WithCompleteHandler(TiaResources.Complete).WithSetLoggingLevelHandler(clientLogging.SetLevel);
            if (options.WatchQualificationPoint is not null) mcp.WithTools<WatchQualificationTools>();
            if (options.WatchQualificationPoint is not null && options.ComponentQualification) mcp.WithTools<WatchAuthoringQualificationTools>();
            if (options.ComponentQualification) mcp.WithTools<ComponentQualificationTools>();
            if (options.PhysicalPlcOnline) mcp.WithTools<PhysicalPlcTools>();
            if (options.TestSuiteScopeProbe) mcp.WithTools<TestSuiteScopeProbeTools>();
#if TESTSUITE_QUALIFICATION
            if (options.TestSuiteQualification) mcp.WithTools<TestSuiteQualificationTools>();
#endif
            if (options.TranslationQualification) mcp.WithTools<TranslationQualificationTools>();
            using var host = builder.Build();
            var handoffService = options.AddInHandoff ? host.Services.GetServices<IHostedService>().OfType<AddInHandoffService>().Single() : null;
            await host.RunAsync();
            if (handoffService?.Failed == true) return 1;
        }
    }
    // Each worker waits up to BridgeClient.WorkerExitBudgetSeconds for its Portal or PLCSIM manager to close; they are independent, so wait for both at once.
    finally { await Task.WhenAll(bridge.DisposeAsync().AsTask(), simulator.DisposeAsync().AsTask()); }
    return bridge.WorkerShutdownSucceeded == true && simulator.Bridge.WorkerShutdownSucceeded == true ? 0 : 1;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception is BridgeException bridgeError ? $"{bridgeError.Code}: {bridgeError.Message}" : exception.ToString());
    return 1;
}
