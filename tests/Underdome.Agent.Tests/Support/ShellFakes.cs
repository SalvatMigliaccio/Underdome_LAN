using System.Collections.Concurrent;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Underdome.Agent.Closing;
using Underdome.Agent.Identity;
using Underdome.Agent.Launching;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;

namespace Underdome.Agent.Tests.Support;

/// <summary>Sessione del cliente finta (piano 040).</summary>
internal sealed class FakeSessionTracker : IClientSessionTracker
{
    private ClientSession? _current;

    public FakeSessionTracker(ClientSession? current) => _current = current;

    public event EventHandler<ClientSession?>? Changed;

    public ClientSession? Current => Volatile.Read(ref _current);

    public ClientSession? Refresh() => Current;

    public void Set(ClientSession? session)
    {
        Volatile.Write(ref _current, session);
        Changed?.Invoke(this, session);
    }
}

/// <summary>Localizzatore del profilo finto (piano 070): restituisce <see cref="Profile"/> e registra i SID chiesti.</summary>
internal sealed class FakeProfileLocator : IClientProfileLocator
{
    public ClientProfile? Profile { get; set; } = new(@"C:\Users\Cliente", @"C:\Users\Public", IsTemporary: false, DirectoryCreatedUtc: null);

    public ConcurrentQueue<string> Requests { get; } = new();

    public ClientProfile? TryGetProfile(SecurityIdentifier sid)
    {
        Requests.Enqueue(sid.Value);
        return Profile;
    }
}

/// <summary>Processi finti: avvio, elenco, sorveglianza, adozione, terminazione e uscita controllati dal test.</summary>
internal sealed class FakeProcesses : IUserProcessLauncher, IProcessSnapshot, IProcessExitWaiter, IProcessTerminator, IProcessInspector
{
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<int, (ProcessEntry Entry, string Path, TaskCompletionSource Exit)> _running = new();
    private int _nextPid = 1000;
    private int _openWatches;

    public FakeProcesses(TimeProvider time) => _time = time;

    public ConcurrentQueue<(int Pid, DateTimeOffset At)> Starts { get; } = new();

    public Func<bool> FailStart { get; set; } = () => false;

    /// <summary>Vero: l'avvio fallisce con <see cref="ProfileUnavailableException"/> (piano 070).</summary>
    public Func<bool> FailProfile { get; set; } = () => false;

    public int StartCount => Starts.Count;

    /// <summary>
    /// Sequenza delle chiamate di sorveglianza, pubblicazione e adozione (piano 069): <c>start:pid</c>, <c>open:pid</c>,
    /// <c>watch-handle:pid</c>, <c>watch-pid:pid</c>, <c>terminate:pid</c>. Le pubblicazioni le aggiunge il test.
    /// </summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>SID dell'utente dei processi aperti per l'adozione (piano 069), salvo <see cref="InspectOverride"/>.</summary>
    public string? DefaultUserSid { get; set; }

    /// <summary>
    /// Valori letti sull'handle dell'adozione al posto di quelli dell'elenco (piano 069, criterio 4): percorso, sessione, SID.
    /// <see langword="null"/> = valori dell'elenco e <see cref="DefaultUserSid"/>.
    /// </summary>
    public Func<int, (string? Path, int? SessionId, string? UserSid)?> InspectOverride { get; set; } = _ => null;

    /// <summary>Vero: <see cref="TryOpen"/> non riesce ad aprire il processo.</summary>
    public Func<int, bool> FailOpen { get; set; } = _ => false;

    /// <summary>Aperture per l'adozione (un solo OpenProcess per candidato, piano 069).</summary>
    public int OpenCount => Calls.Count(c => c.StartsWith("open:", StringComparison.Ordinal));

    /// <summary>Handle di creazione restituiti da <see cref="StartShellAsync"/>; <see langword="false"/> simula un avvio senza handle.</summary>
    public bool ReturnShellHandle { get; set; } = true;

    /// <summary>Processo gia' in esecuzione (es. avviato da Windows come shell dell'utente).</summary>
    public int AddRunning(string path, int sessionId)
    {
        var pid = Interlocked.Increment(ref _nextPid);
        _running[pid] = (new ProcessEntry(pid, Path.GetFileName(path), sessionId), path, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        return pid;
    }

    public void Exit(int pid)
    {
        if (_running.TryRemove(pid, out var process))
        {
            process.Exit.TrySetResult();
        }
    }

    public bool IsWaited(int pid) => _running.TryGetValue(pid, out _);

    public async Task<LaunchedProcess> StartShellAsync(ClientSession session, string executablePath, CancellationToken cancellationToken)
    {
        var launched = await StartAsync(session, executablePath, null, null, cancellationToken);
        Calls.Enqueue($"start:{launched.ProcessId}");

        // Handle finto che non possiede nulla: il PID nel valore serve solo a riconoscerlo in Watch.
        return ReturnShellHandle ? launched with { Handle = FakeHandle(launched.ProcessId) } : launched;
    }

    public static SafeProcessHandle FakeHandle(int pid) => new(new IntPtr(pid), ownsHandle: false);

    public Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments, string? workingDirectory, CancellationToken cancellationToken)
    {
        if (FailProfile())
        {
            throw new ProfileUnavailableException();
        }

        if (FailStart())
        {
            throw new UserProcessStartException(5, new InvalidOperationException("accesso negato"));
        }

        Assert.Null(arguments);
        var pid = AddRunning(executablePath, session.SessionId);
        Starts.Enqueue((pid, _time.GetUtcNow()));
        return Task.FromResult(new LaunchedProcess(pid, _time.GetUtcNow()));
    }

    public IReadOnlyList<ProcessEntry> Capture() => [.. _running.Values.Select(v => v.Entry)];

    public string? TryGetImagePath(int processId) => _running.TryGetValue(processId, out var p) ? p.Path : null;

    /// <summary>Sorveglianze aperte e non ancora rilasciate (piano 054, criterio 8).</summary>
    public int OpenWatches => Volatile.Read(ref _openWatches);

    /// <summary>Vero: la sorveglianza non riesce ad aprire il processo (piano 054, criterio 8).</summary>
    public Func<int, bool> FailWatch { get; set; } = _ => false;

    /// <summary>Esito della terminazione (predefinito: il processo esce subito).</summary>
    public Func<int, ProcessTerminateOutcome> TerminateBehavior { get; set; } = _ => ProcessTerminateOutcome.Terminated;

    /// <summary>Vero: il processo terminato esce davvero (falso = resta vivo, es. non libera il mutex in tempo).</summary>
    public Func<int, bool> ExitOnTerminate { get; set; } = _ => true;

    public ConcurrentQueue<(int Pid, DateTimeOffset At)> Terminations { get; } = new();

    public IProcessExitWatch? TryWatch(int processId)
    {
        Calls.Enqueue($"watch-pid:{processId}");
        if (FailWatch(processId) || !_running.TryGetValue(processId, out var p))
        {
            return null;
        }

        Interlocked.Increment(ref _openWatches);
        return new FakeWatch(p.Exit.Task, () => Interlocked.Decrement(ref _openWatches));
    }

    public IProcessExitWatch Watch(SafeProcessHandle handle, int processId)
    {
        Assert.False(handle.IsClosed);
        Assert.Equal(processId, (int)handle.DangerousGetHandle());
        Calls.Enqueue($"watch-handle:{processId}");
        Interlocked.Increment(ref _openWatches);

        // Processo gia' uscito: l'attesa sull'handle termina subito.
        var exited = _running.TryGetValue(processId, out var p) ? p.Exit.Task : Task.CompletedTask;
        return new FakeWatch(exited, () => Interlocked.Decrement(ref _openWatches));
    }

    public IInspectedProcess? TryOpen(int processId)
    {
        Calls.Enqueue($"open:{processId}");
        if (FailOpen(processId) || !_running.TryGetValue(processId, out var p))
        {
            return null;
        }

        var values = InspectOverride(processId) ?? (p.Path, p.Entry.SessionId, DefaultUserSid);
        return new Inspected(processId, values.Path, values.SessionId, values.UserSid);
    }

    public ProcessTerminateOutcome TryTerminate(int processId, out int win32Error)
    {
        Calls.Enqueue($"terminate:{processId}");
        Terminations.Enqueue((processId, _time.GetUtcNow()));
        var outcome = TerminateBehavior(processId);
        win32Error = outcome == ProcessTerminateOutcome.AccessDenied ? 5 : 0;
        if (outcome == ProcessTerminateOutcome.Terminated && ExitOnTerminate(processId))
        {
            Exit(processId);
        }

        return outcome;
    }

    private sealed class Inspected(int processId, string? path, int? sessionId, string? userSid) : IInspectedProcess
    {
        public int ProcessId { get; } = processId;

        public SafeProcessHandle Handle { get; } = FakeHandle(processId);

        public string? ReadImagePath() => path;

        public int? ReadSessionId() => sessionId;

        public string? ReadUserSid() => userSid;

        public void Dispose() => Handle.Dispose();
    }

    private sealed class FakeWatch(Task exited, Action release) : IProcessExitWatch
    {
        private int _disposed;

        public Task Exited { get; } = exited;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                release();
            }
        }
    }
}
