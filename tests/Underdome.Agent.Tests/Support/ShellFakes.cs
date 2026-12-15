using System.Collections.Concurrent;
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

/// <summary>Processi finti: avvio, elenco e uscita controllati dal test.</summary>
internal sealed class FakeProcesses : IUserProcessLauncher, IProcessSnapshot, IProcessExitWaiter
{
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<int, (ProcessEntry Entry, string Path, TaskCompletionSource Exit)> _running = new();
    private int _nextPid = 1000;

    public FakeProcesses(TimeProvider time) => _time = time;

    public ConcurrentQueue<(int Pid, DateTimeOffset At)> Starts { get; } = new();

    public Func<bool> FailStart { get; set; } = () => false;

    public int StartCount => Starts.Count;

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

    public Task<LaunchedProcess> StartAsync(ClientSession session, string executablePath, string? arguments, string? workingDirectory, CancellationToken cancellationToken)
    {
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

    public Task WaitForExitAsync(int processId, CancellationToken cancellationToken) =>
        _running.TryGetValue(processId, out var p) ? p.Exit.Task.WaitAsync(cancellationToken) : Task.CompletedTask;
}
