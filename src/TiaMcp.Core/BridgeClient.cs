using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace TiaMcp.Core;

/// <summary>TimeoutSeconds bounds one ordinary operation; operations in <see cref="BridgeClient.LongOperations"/> get
/// max(TimeoutSeconds, LongTimeoutSeconds), and so does the mutation_dispatch of an admitted one. QueueTimeoutSeconds (default
/// TimeoutSeconds) is only the wait behind another running call.</summary>
public sealed record BridgeOptions(string WorkerPath, string? ApiDirectory = null, int TimeoutSeconds = 120,
    IReadOnlyList<string>? WorkerPrefixArguments = null, bool Disabled = false, int? QueueTimeoutSeconds = null, int LongTimeoutSeconds = 900);

public interface IBridgeClient
{
    Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default);
}

/// <summary>A response that arrived after its caller cancelled or timed out; the worker finished the request on its own.</summary>
public sealed record LateBridgeResponse(string Operation, string RequestId, bool Succeeded, string? ErrorCode, DateTimeOffset ReceivedAt);

/// <summary>A call that timed out or was cancelled after its request reached the worker, while the pipe stays intact and the worker's
/// reply is still awaited. <see cref="LateReply"/> completes with that reply once the worker sends it: its result, a
/// <see cref="BridgeOperationException"/> for a structured worker failure, or the transport error if the connection ends first.
/// Observing it sends nothing and replays nothing; the bridge itself still records the reply on its next call.</summary>
public sealed class BridgeInterruptedException(string code, string message, string operation, Task<JsonElement> lateReply) : BridgeException(code, message)
{
    public string Operation { get; } = operation;
    public Task<JsonElement> LateReply { get; } = lateReply;
}

/// <summary>One serialized engineering session. A cancelled or timed-out request keeps running in the worker and is never
/// replayed: later calls are refused until its response arrives, which is then recorded. After a broken transport the next call
/// starts a fresh worker once the old one has exited (never while it still runs); the old worker's state is gone.</summary>
public sealed class BridgeClient(BridgeOptions options) : IBridgeClient, IAsyncDisposable
{
    public const int WorkerExitBudgetSeconds = 120;
    // Worker operations that legitimately outlast an ordinary call: project open/copy/upgrade, compile-backed changes, attach behind the Openness dialog,
    // and the online operations on a real target (a download or upload ends with the target, not with the ordinary deadline; a Host timeout would
    // leave its outcome unknown while the worker carries on).
    // An admitted mutation reaches the worker as mutation_dispatch, which gets the deadline of the operation its lease admitted.
    public static readonly IReadOnlySet<string> LongOperations = new HashSet<string>(StringComparer.Ordinal)
    {
        "attach", "start", "project_open", "project_open_copy", "project_copy", "project_archive", "project_upgrade", "project_retrieve",
        "change_apply", "change_restore", "scratch_create", "simulation_download", "simulation_provision_scratch_credential", "plc_station_upload", "plc_online_compare",
        "library_compare_sweep_input", "project_estate_inventory_input",
        "plc_physical_online_compare", "plc_physical_station_upload", "plc_physical_download", "drive_online_read",
        "drive_online_parameter_set", "drive_online_activation_set", "drive_online_ram_to_rom", "drive_online_download", "drive_online_upload",
    };
    private const int RecoveryExitGraceSeconds = 5;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeServerStream? _pipe;
    private BoundedLineReader? _reader;
    private Process? _worker;
    private bool _faulted;
    private bool _disposed;
    private Task<string>? _inflight;
    private string? _inflightOperation, _inflightId;
    private readonly List<LateBridgeResponse> _late = [];
    // shortcut: only the shared-mutation lease release is held back; add other cleanup calls here if they need the same.
    private static readonly HashSet<string> DeferredCleanups = new(StringComparer.Ordinal) { "mutation_end" };
    private readonly List<(string Operation, string Id, string Frame)> _deferred = [];
    // Under the gate: the operation the worker's current shared-mutation lease admitted, from the last mutation_begin it answered until
    // mutation_end or a lost connection. The worker holds one such lease at a time; its mutation_dispatch runs this operation.
    private string? _admittedOperation;
    public IReadOnlyList<LateBridgeResponse> LateResponses { get { lock (_late) return _late.ToArray(); } }
    public bool? WorkerShutdownSucceeded { get; private set; }

    public async Task<JsonElement> CallAsync(string operation, object? arguments = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(operation)) throw new ArgumentException("Operation is required.", nameof(operation));
        var id = Guid.NewGuid().ToString("N");
        var frame = BridgeProtocol.EncodeRequest(id, operation, arguments); // Rejects an oversized request before waiting.
        // A queued call has sent nothing, so giving up here is always safe.
        int queueSeconds = options.QueueTimeoutSeconds ?? options.TimeoutSeconds;
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(queueSeconds), cancellationToken))
            throw new BridgeException("QueueTimeout", $"{operation} waited {queueSeconds} s for the engineering worker: another bridge call is still running; nothing was sent.");
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (options.Disabled) throw new BridgeException("NativeWorkersDisabled", "This Host disables Siemens engineering and simulator workers. Use supplied-document tools, or use an engineering package on a Siemens-equipped workstation.");
            if (_faulted) await RecoverFaultedAsync();
            if (operation == "mutation_end") _admittedOperation = null; // Also when it is held back behind an interrupted dispatch.
            await SettleInterruptedAsync(operation, id, frame);
            // Owner discovery observes an existing connection; it must not create one.
            if (operation == "addin_owner_context" && _pipe is null)
                throw new BridgeException("AddInOwnerUnavailable", "No connected worker owns this Host session. Owner observation never starts or attaches a worker.");
            var response = await SendAsync(operation, id, frame, cancellationToken);
            if (operation == "mutation_begin") _admittedOperation = AdmittedOperation(frame);
            return response;
        }
        finally { _gate.Release(); }
    }

    // The operation a mutation_begin request asks the worker to admit, read from the frame the worker received.
    private static string? AdmittedOperation(string frame)
    {
        using var request = JsonDocument.Parse(frame);
        var arguments = request.RootElement.GetProperty("arguments");
        return arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("operation", out var kind) && kind.ValueKind == JsonValueKind.String
            ? kind.GetString() : null;
    }

    // Under the gate. An admitted mutation's dispatch runs the operation its lease admitted and gets that operation's deadline.
    private int DeadlineSeconds(string operation) =>
        LongOperations.Contains(operation == "mutation_dispatch" ? _admittedOperation ?? operation : operation)
            ? Math.Max(options.TimeoutSeconds, options.LongTimeoutSeconds) : options.TimeoutSeconds;

    // Under the gate.
    private async Task<JsonElement> SendAsync(string operation, string id, string frame, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(DeadlineSeconds(operation)));
        bool sent = false, interrupted = false;
        try
        {
            await EnsureConnectedAsync(deadline.Token);
            var bytes = Encoding.UTF8.GetBytes(frame + "\n");
            sent = true; // From here the worker may have received the request.
            await _pipe!.WriteAsync(bytes, deadline.Token);
            await _pipe.FlushAsync(deadline.Token);
            // The read itself is never cancelled: a cancelled pipe read could drop part of a frame.
            var read = _reader!.ReadAsync(CancellationToken.None);
            if (await Task.WhenAny(read, Task.Delay(Timeout.Infinite, deadline.Token)) != read)
            {
                // Do not kill an engineering operation in progress. Its response is collected by a later call; the caller may
                // observe it as it arrives (a mutation admission settles from it).
                _inflight = read; _inflightOperation = operation; _inflightId = id; interrupted = true;
                throw new BridgeInterruptedException(cancellationToken.IsCancellationRequested ? "CancelledOutcomeUnknown" : "TimeoutOutcomeUnknown",
                    "The bridge call was interrupted. It may still be running in TIA and will not be retried automatically. " +
                    "Later calls are refused with PreviousOperationRunning until it finishes; meanwhile change_status progressOnly=true reads a change's progress without the worker. " +
                    "Then inspect its outcome (for a change, change_status).", operation, LateReply(read, id));
            }
            return BridgeProtocol.DecodeResponse(await read, id);
        }
        catch (BridgeOperationException) { throw; }
        catch (BridgeException) when (interrupted) { throw; }
        catch (Exception ex)
        {
            // Before the frame is written nothing can run in TIA: drop only this connection; the next call starts a worker.
            _faulted = sent;
            if (_pipe is not null) await _pipe.DisposeAsync();
            _pipe = null; _admittedOperation = null;
            if (ex is OperationCanceledException && !sent)
            {
                if (cancellationToken.IsCancellationRequested) throw;
                throw new BridgeException("WorkerConnectTimeout", "The worker did not connect within the bridge timeout; no request was sent.", ex);
            }
            // Do not kill an engineering operation in progress. The worker observes EOF after its call returns.
            if (ex is OperationCanceledException)
                throw new BridgeException(cancellationToken.IsCancellationRequested ? "CancelledOutcomeUnknown" : "TimeoutOutcomeUnknown",
                    "The bridge call was interrupted. It may still be running in TIA and will not be retried automatically.", ex);
            if (ex is BridgeException) throw;
            throw new BridgeException("WorkerDisconnected", "The TIA worker connection failed: " + ex.Message, ex);
        }
    }

    // The interrupted request's reply, decoded as the worker sends it. A fault nobody observes is not reported as unobserved.
    private static Task<JsonElement> LateReply(Task<string> read, string id)
    {
        var reply = Decode(read, id);
        _ = reply.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return reply;
        static async Task<JsonElement> Decode(Task<string> read, string id) => BridgeProtocol.DecodeResponse(await read.ConfigureAwait(false), id);
    }

    // Under the gate. A lost connection leaves the old worker to exit on EOF; once it has, the next call may start a fresh one.
    // The old worker's TIA attachment, open projects and held leases are gone with it, and its previous request is never replayed.
    private async Task RecoverFaultedAsync()
    {
        if (_worker is { HasExited: false } running)
        {
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(RecoveryExitGraceSeconds));
            try { await running.WaitForExitAsync(grace.Token); } catch (OperationCanceledException) { }
        }
        if (_worker is { HasExited: false } alive)
            throw new BridgeException("BridgeFaulted", $"The previous operation lost its connection or timed out and its worker (process {alive.Id}) is still running. Its outcome may be unknown. " +
                "Wait for it to exit, inspect TIA, then call again to start a fresh worker; no request was retried and the worker is never terminated.");
        _faulted = false; _inflight = null; _inflightOperation = _inflightId = null; _deferred.Clear(); _reader = null; _admittedOperation = null;
        Console.Error.WriteLine(JsonSerializer.Serialize(new { bridgeRecovered = new { previousWorkerExited = true } }));
    }

    // Under the gate: refuse while an interrupted request still runs; once it ended, record its response or fault the bridge.
    // A held cleanup (the interrupted dispatch's lease release) is delivered first, right after the late response.
    private async Task SettleInterruptedAsync(string operation, string id, string frame)
    {
        if (_inflight is null) return;
        if (!_inflight.IsCompleted)
        {
            bool held = DeferredCleanups.Contains(operation);
            if (held) _deferred.Add((operation, id, frame));
            throw new BridgeException("PreviousOperationRunning", $"The interrupted {_inflightOperation} request is still running in the worker; nothing was sent. " +
                (held ? operation + " is held and delivered as soon as it finishes." : "Try again after it finishes. It is never replayed."));
        }
        var finished = _inflight; _inflight = null;
        try
        {
            string response = await finished;
            bool succeeded = true; string? code = null;
            try { BridgeProtocol.DecodeResponse(response, _inflightId!); }
            catch (BridgeOperationException error) { succeeded = false; code = error.Code; }
            lock (_late) _late.Add(new LateBridgeResponse(_inflightOperation!, _inflightId!, succeeded, code, DateTimeOffset.UtcNow));
            Console.Error.WriteLine(JsonSerializer.Serialize(new { bridgeLateResponse = new { operation = _inflightOperation, requestId = _inflightId, succeeded, errorCode = code } }));
        }
        catch (Exception ex) when (ex is not BridgeOperationException)
        {
            _faulted = true;
            if (_pipe is not null) await _pipe.DisposeAsync();
            _pipe = null;
            throw new BridgeException("BridgeFaulted", "The interrupted operation lost its connection before responding. Its outcome may be unknown. Inspect TIA; the next call starts a fresh worker once the old one has exited. No request was sent.", ex);
        }
        var cleanups = _deferred.ToArray(); _deferred.Clear();
        for (int i = 0; i < cleanups.Length; i++)
        {
            string? cleanupError = null;
            // SendAsync faults the bridge itself on a broken transport, and makes a timed-out cleanup the interrupted request.
            try { await SendAsync(cleanups[i].Operation, cleanups[i].Id, cleanups[i].Frame, CancellationToken.None); }
            catch (BridgeException error) { cleanupError = error.Code; }
            Console.Error.WriteLine(JsonSerializer.Serialize(new { bridgeDeferredCleanup = new { operation = cleanups[i].Operation, errorCode = cleanupError } }));
            if (_faulted)
                throw new BridgeException("BridgeFaulted", $"The held {cleanups[i].Operation} lost its connection. Its outcome may be unknown. Inspect TIA; the next call starts a fresh worker once the old one has exited. No further request was sent.");
            if (_inflight is not null)
            {
                // The cleanup itself still runs: hold the rest again and refuse or settle this call like any other.
                _deferred.AddRange(cleanups[(i + 1)..]);
                await SettleInterruptedAsync(operation, id, frame);
                return;
            }
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_pipe is not null) { VerifyWorkerPeer(); return; }
        if (!OperatingSystem.IsWindows())
            throw new BridgeException("WorkerPlatformUnsupported", "Native worker process verification requires Windows; no worker was started.");
        if (!File.Exists(options.WorkerPath))
            throw new BridgeException("WorkerNotFound", "Build the V21 worker or set --worker to its executable: " + options.WorkerPath);
        var pipeName = "TiaMcp-" + Guid.NewGuid().ToString("N");
        _pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(options.WorkerPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(options.WorkerPath))!
        };
        foreach (var argument in options.WorkerPrefixArguments ?? []) start.ArgumentList.Add(argument);
        start.ArgumentList.Add("--pipe");
        start.ArgumentList.Add(pipeName);
        if (options.ApiDirectory is not null)
        {
            start.ArgumentList.Add("--api-dir");
            start.ArgumentList.Add(options.ApiDirectory);
        }
        // A previous worker never received a request on its dropped pipe; it exits on its own, so only the handle is released.
        _worker?.Dispose(); _worker = null;
        _worker = Process.Start(start) ?? throw new BridgeException("WorkerStartFailed", "Could not launch the V21 worker.");
        // Retain the launched process handle; never reopen a possibly recycled PID.
        _ = _worker.SafeHandle;
        _worker.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine("[V21] " + e.Data); };
        _worker.OutputDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine("[V21 stdout] " + e.Data); };
        _worker.BeginErrorReadLine();
        _worker.BeginOutputReadLine();
        var connected = _pipe.WaitForConnectionAsync(cancellationToken);
        var exited = _worker.WaitForExitAsync(cancellationToken);
        var completed = await Task.WhenAny(connected, exited);
        if (completed == exited && !connected.IsCompletedSuccessfully)
        {
            await exited;
            throw new BridgeException("WorkerExited", $"The V21 worker exited with code {_worker.ExitCode} before connecting.");
        }
        await connected;
        VerifyWorkerPeer();
        _reader = new BoundedLineReader(_pipe, BridgeProtocol.MaxResponseBytes);
    }

    private void VerifyWorkerPeer()
    {
        if (_worker!.HasExited)
            throw new BridgeException("WorkerExited", "The launched worker has exited; no request was sent.");
        if (!GetNamedPipeClientProcessId(_pipe!.SafePipeHandle, out uint peerId))
            throw new BridgeException("WorkerPeerVerificationFailed", "Cannot verify the connected worker process; no request was sent.", new Win32Exception(Marshal.GetLastPInvokeError()));
        if (peerId != _worker.Id)
            throw new BridgeException("WorkerPeerMismatch", "The connected pipe peer is not the launched worker; no request was sent.");
        if (_worker.HasExited)
            throw new BridgeException("WorkerExited", "The launched worker has exited; no request was sent.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            WorkerShutdownSucceeded = _worker is null;
            if (_pipe is not null) await _pipe.DisposeAsync();
            // EOF releases the worker's attachment. Never terminate a TIA process here.
            if (_worker is not null)
            {
                var workerId = _worker.Id;
                var startedAtUtc = _worker.StartTime.ToUniversalTime();
                bool exited = false;
                int? exitCode = null;
                var exitWait = Stopwatch.StartNew();
                try
                {
                    // The worker exits only after its owned Portal closes: 42.2 s measured after a
                    // 1.5 h, 48-block capture, plus PLCSIM manager shutdown of just over ten seconds.
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(WorkerExitBudgetSeconds));
                    await _worker.WaitForExitAsync(deadline.Token);
                    exited = true;
                    exitCode = _worker.ExitCode;
                    WorkerShutdownSucceeded = exitCode == 0;
                }
                catch (OperationCanceledException) { /* Native work may still be in flight; never kill it. */ }
                finally
                {
                    Console.Error.WriteLine(JsonSerializer.Serialize(new
                    {
                        bridgeWorkerExit = new
                        {
                            processId = workerId,
                            startedAtUtc,
                            processExitVerified = exited,
                            exitCode,
                            waitBudgetSeconds = WorkerExitBudgetSeconds,
                            elapsedMs = exitWait.ElapsedMilliseconds,
                            forcedTermination = false,
                            projectLockReleaseVerified = false
                        }
                    }, BridgeProtocol.Json));
                    _worker.Dispose();
                }
            }
        }
        finally { _gate.Release(); }
    }
}
