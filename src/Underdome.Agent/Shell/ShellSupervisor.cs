using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Launching;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Shell;

/// <summary>
/// Supervisione della shell (piano 040, par. 5.4; AG-08, Q67):
/// <list type="bullet">
/// <item>con una sessione del cliente e nessuna shell in quella sessione (stesso percorso, stessa sessione) la avvia come
///   utente cliente, senza argomenti; una shell gia' presente viene <b>adottata</b>, senza doppioni;</item>
/// <item>all'uscita, se la sessione e' la stessa e l'agente non si ferma, nuovo avvio dopo
///   <c>Agent:Shell:RestartDelayMilliseconds</c>; si registrano i millisecondi tra uscita e nuovo avvio (misura di AG-08);</item>
/// <item>piu' di <c>CrashLoopThreshold</c> uscite in <c>CrashLoopWindowSeconds</c> → un avviso <c>shell-crash-loop</c> per
///   finestra, riavvii con <c>CrashLoopDelayMilliseconds</c>;</item>
/// <item>logout o arresto dell'agente → nessun riavvio e nessuna chiusura forzata della shell;</item>
/// <item>avvio fallito → <c>Error</c> con il codice Win32, avviso <c>shell-start-failed</c>, nuovo tentativo dopo
///   <c>StartRetryDelayMilliseconds</c>.</item>
/// </list>
/// </summary>
// Req: AG-08, AG-06, AG-04, SC-01, NF-03, NF-09
internal sealed class ShellSupervisor : BackgroundService
{
    private readonly IClientSessionTracker _sessions;
    private readonly IUserProcessLauncher _launcher;
    private readonly IProcessSnapshot _processes;
    private readonly IProcessExitWaiter _exits;
    private readonly IAlertReporter _alerts;
    private readonly TimeProvider _time;
    private readonly AgentShellOptions _options;
    private readonly ILogger<ShellSupervisor> _logger;
    private readonly Queue<DateTimeOffset> _recentExits = new();
    private DateTimeOffset? _lastCrashLoopAlert;
    private bool _startFailureReported;
    private TaskCompletionSource _sessionChanged = NewSignal();

    public ShellSupervisor(
        IClientSessionTracker sessions,
        IUserProcessLauncher launcher,
        IProcessSnapshot processes,
        IProcessExitWaiter exits,
        IAlertReporter alerts,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<ShellSupervisor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _sessions = sessions;
        _launcher = launcher;
        _processes = processes;
        _exits = exits;
        _alerts = alerts;
        _time = time;
        _options = options.Value.Shell;
        _logger = logger;
        _sessions.Changed += (_, _) => Volatile.Read(ref _sessionChanged).TrySetResult();
    }

    /// <summary>Processo della shell seguito ora (per i test e per il piano 041).</summary>
    public int? CurrentProcessId { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var path = _options.ExpandedExecutablePath;
        if (path.Length == 0)
        {
            AgentLog.ShellSupervisionDisabled(_logger);
            return;
        }

        try
        {
            await SuperviseAsync(path, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Arresto dell'agente: la shell resta com'e'.
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task SuperviseAsync(string path, CancellationToken stoppingToken)
    {
        long? exitTimestamp = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var signal = Volatile.Read(ref _sessionChanged);
            var session = exitTimestamp is null ? _sessions.Current : _sessions.Refresh();
            if (session is null)
            {
                // Nessun cliente collegato (o logout): nessun riavvio finche' non c'e' una sessione.
                exitTimestamp = null;
                CurrentProcessId = null;
                await WaitForSessionChangeAsync(signal, stoppingToken).ConfigureAwait(false);
                continue;
            }

            var pid = FindShell(path, session.SessionId);
            if (pid is { } adopted)
            {
                AgentLog.ShellAdopted(_logger, adopted, session.SessionId);
            }
            else
            {
                pid = await TryStartAsync(path, session, exitTimestamp, stoppingToken).ConfigureAwait(false);
                if (pid is null)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(_options.StartRetryDelayMilliseconds), _time, stoppingToken).ConfigureAwait(false);
                    continue;
                }
            }

            exitTimestamp = null;
            CurrentProcessId = pid;
            var exited = await WaitForExitOrSessionChangeAsync(pid.Value, session, stoppingToken).ConfigureAwait(false);
            CurrentProcessId = null;
            if (!exited)
            {
                // Sessione cambiata: si segue quella nuova (la shell della vecchia non si chiude a forza).
                continue;
            }

            exitTimestamp = _time.GetTimestamp();
            var delay = RecordExitAndGetDelay(pid.Value);
            await Task.Delay(delay, _time, stoppingToken).ConfigureAwait(false);
        }
    }

    private int? FindShell(string path, int sessionId)
    {
        var imageName = Path.GetFileName(path);
        foreach (var entry in _processes.Capture())
        {
            if (entry.SessionId == sessionId
                && string.Equals(entry.ImageName, imageName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_processes.TryGetImagePath(entry.ProcessId), path, StringComparison.OrdinalIgnoreCase))
            {
                return entry.ProcessId;
            }
        }

        return null;
    }

    private async Task<int?> TryStartAsync(string path, ClientSession session, long? exitTimestamp, CancellationToken stoppingToken)
    {
        try
        {
            var launched = await _launcher.StartAsync(session, path, null, null, stoppingToken).ConfigureAwait(false);
            _startFailureReported = false;
            if (exitTimestamp is { } exited)
            {
                // AG-08: tempo tra l'uscita e il nuovo processo (sul PC pilota deve restare <= 3000 ms).
                var elapsed = (long)_time.GetElapsedTime(exited).TotalMilliseconds;
                AgentLog.ShellRestarted(_logger, launched.ProcessId, session.SessionId, elapsed);
            }
            else
            {
                AgentLog.ShellStarted(_logger, launched.ProcessId, session.SessionId);
            }

            return launched.ProcessId;
        }
        catch (UserProcessStartException ex)
        {
            AgentLog.ShellStartFailed(_logger, ex.Win32Error, ex);
            if (!_startFailureReported)
            {
                // Un solo avviso finche' un avvio non riesce (niente coda piena di avvisi uguali).
                _startFailureReported = true;
                _alerts.Report(AgentAlertType.AgentError, "shell-start-failed", "La shell della postazione non si avvia.");
            }

            return null;
        }
    }

    private async Task<bool> WaitForExitOrSessionChangeAsync(int pid, ClientSession session, CancellationToken stoppingToken)
    {
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var exit = _exits.WaitForExitAsync(pid, waitCts.Token);
        while (true)
        {
            var signal = Volatile.Read(ref _sessionChanged);
            var finished = await Task.WhenAny(exit, signal.Task).ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
            if (finished == exit)
            {
                await exit.ConfigureAwait(false);
                return true;
            }

            Interlocked.CompareExchange(ref _sessionChanged, NewSignal(), signal);
            if (_sessions.Current is not { } current || current.SessionId != session.SessionId || current.UserSid != session.UserSid)
            {
                await waitCts.CancelAsync().ConfigureAwait(false);
                try
                {
                    await exit.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Attesa annullata.
                }

                AgentLog.ShellSessionEnded(_logger, pid, session.SessionId);
                return false;
            }
        }
    }

    private async Task WaitForSessionChangeAsync(TaskCompletionSource signal, CancellationToken stoppingToken)
    {
        await signal.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
        Interlocked.CompareExchange(ref _sessionChanged, NewSignal(), signal);
    }

    private TimeSpan RecordExitAndGetDelay(int pid)
    {
        var now = _time.GetUtcNow();
        var window = TimeSpan.FromSeconds(_options.CrashLoopWindowSeconds);
        _recentExits.Enqueue(now);
        while (_recentExits.Count > 0 && now - _recentExits.Peek() > window)
        {
            _recentExits.Dequeue();
        }

        AgentLog.ShellExited(_logger, pid, _recentExits.Count);
        if (_recentExits.Count <= _options.CrashLoopThreshold)
        {
            return TimeSpan.FromMilliseconds(_options.RestartDelayMilliseconds);
        }

        if (_lastCrashLoopAlert is not { } last || now - last >= window)
        {
            _lastCrashLoopAlert = now;
            AgentLog.ShellCrashLoop(_logger, _recentExits.Count, _options.CrashLoopWindowSeconds);
            _alerts.Report(AgentAlertType.AgentError, "shell-crash-loop", "La shell della postazione si chiude di continuo.");
        }

        return TimeSpan.FromMilliseconds(_options.CrashLoopDelayMilliseconds);
    }
}
