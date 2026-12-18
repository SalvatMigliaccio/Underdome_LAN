using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Closing;
using Underdome.Agent.Configuration;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Launching;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Shell;

/// <summary>
/// Supervisione della shell (piano 040, par. 5.4; AG-08, Q67; piano 054, par. 5.2, Q93):
/// <list type="bullet">
/// <item>con una sessione del cliente e nessuna shell in quella sessione (stesso percorso, stessa sessione) la avvia come
///   utente cliente, senza argomenti;</item>
/// <item>una shell gia' presente viene <b>adottata</b> solo al primo controllo dopo l'avvio dell'agente (<c>Wts</c>) o sempre
///   (<c>CurrentUser</c>, sviluppo); in ogni altro momento in <c>Wts</c> e' <b>estranea</b>: si termina, si attende la sua uscita
///   fino a <c>Agent:Shell:ForeignShellExitTimeoutMilliseconds</c> e si avvia quella dell'agente (avviso <c>foreign-shell</c>
///   una volta per sessione del cliente);</item>
/// <item>il PID seguito si pubblica in <see cref="SupervisedShellProcess"/> solo con un handle aperto e si azzera subito
///   all'uscita osservata o al cambio di sessione (la pipe accetta solo quel processo);</item>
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
    private readonly IProcessTerminator _terminator;
    private readonly SupervisedShellProcess _supervised;
    private readonly IAlertReporter _alerts;
    private readonly TimeProvider _time;
    private readonly AgentShellOptions _options;
    private readonly AgentSessionMode _mode;
    private readonly ILogger<ShellSupervisor> _logger;
    private readonly Queue<DateTimeOffset> _recentExits = new();
    private DateTimeOffset? _lastCrashLoopAlert;
    private bool _startFailureReported;
    private ClientSession? _foreignAlertSession;
    private TaskCompletionSource _sessionChanged = NewSignal();

    public ShellSupervisor(
        IClientSessionTracker sessions,
        IUserProcessLauncher launcher,
        IProcessSnapshot processes,
        IProcessExitWaiter exits,
        IProcessTerminator terminator,
        SupervisedShellProcess supervised,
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
        _terminator = terminator;
        _supervised = supervised;
        _alerts = alerts;
        _time = time;
        _options = options.Value.Shell;
        _mode = options.Value.SessionMode;
        _logger = logger;
        _sessions.Changed += (_, _) => Volatile.Read(ref _sessionChanged).TrySetResult();
    }

    /// <summary>Processo della shell seguito ora (lettura di <see cref="SupervisedShellProcess"/>; test e piano 041).</summary>
    public int? CurrentProcessId => _supervised.ProcessId;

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
        var firstCheck = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            var signal = Volatile.Read(ref _sessionChanged);
            var session = exitTimestamp is null ? _sessions.Current : _sessions.Refresh();

            // Q93: in Wts l'adozione vale solo al primo controllo dopo l'avvio dell'agente; in CurrentUser sempre (Q70).
            var adoptionAllowed = firstCheck || _mode == AgentSessionMode.CurrentUser;
            firstCheck = false;
            if (session is null)
            {
                // Nessun cliente collegato (o logout): nessun riavvio finche' non c'e' una sessione.
                exitTimestamp = null;
                await WaitForSessionChangeAsync(signal, stoppingToken).ConfigureAwait(false);
                continue;
            }

            var found = FindShells(path, session.SessionId);
            int pid;
            LaunchedProcess? launched = null;
            if (adoptionAllowed && found.Count > 0)
            {
                pid = found[0];
            }
            else
            {
                if (found.Count > 0)
                {
                    await TerminateForeignAsync(found, session, stoppingToken).ConfigureAwait(false);
                }

                launched = await TryStartAsync(path, session, stoppingToken).ConfigureAwait(false);
                if (launched is null)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(_options.StartRetryDelayMilliseconds), _time, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                pid = launched.ProcessId;
            }

            bool exited;
            var watch = _exits.TryWatch(pid);
            try
            {
                if (watch is null || watch.Exited.IsCompleted)
                {
                    // Processo gia' uscito o non apribile: nessuna pubblicazione del PID, vale come uscita.
                    exited = true;
                    LogStart(pid, session, launched, exitTimestamp);
                }
                else
                {
                    // Prima la pubblicazione (con l'handle aperto), poi i log.
                    _supervised.Set(pid);
                    LogStart(pid, session, launched, exitTimestamp);
                    exited = await WaitForExitOrSessionChangeAsync(watch.Exited, pid, session, stoppingToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _supervised.Clear(pid);
                watch?.Dispose();
            }

            exitTimestamp = null;
            if (!exited)
            {
                // Sessione cambiata: si segue quella nuova (la shell della vecchia non si chiude a forza).
                continue;
            }

            exitTimestamp = _time.GetTimestamp();
            var delay = RecordExitAndGetDelay(pid);
            await Task.Delay(delay, _time, stoppingToken).ConfigureAwait(false);
        }
    }

    private void LogStart(int pid, ClientSession session, LaunchedProcess? launched, long? exitTimestamp)
    {
        if (launched is null)
        {
            AgentLog.ShellAdopted(_logger, pid, session.SessionId);
        }
        else if (exitTimestamp is { } exited)
        {
            // AG-08: tempo tra l'uscita e il nuovo processo (sul PC pilota deve restare <= 3000 ms).
            var elapsed = (long)_time.GetElapsedTime(exited).TotalMilliseconds;
            AgentLog.ShellRestarted(_logger, pid, session.SessionId, elapsed);
        }
        else
        {
            AgentLog.ShellStarted(_logger, pid, session.SessionId);
        }
    }

    private List<int> FindShells(string path, int sessionId)
    {
        var imageName = Path.GetFileName(path);
        var found = new List<int>();
        foreach (var entry in _processes.Capture())
        {
            if (entry.SessionId == sessionId
                && string.Equals(entry.ImageName, imageName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_processes.TryGetImagePath(entry.ProcessId), path, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(entry.ProcessId);
            }
        }

        return found;
    }

    /// <summary>
    /// Q93: shell non avviata dal supervisore nella sessione del cliente → terminazione (stessa API di <c>AppCloser</c>) e attesa
    /// della sua uscita, al massimo <c>ForeignShellExitTimeoutMilliseconds</c>, perche' liberi il mutex d'istanza singola.
    /// </summary>
    private async Task TerminateForeignAsync(List<int> pids, ClientSession session, CancellationToken stoppingToken)
    {
        if (_foreignAlertSession is not { } reported || reported.SessionId != session.SessionId || reported.UserSid != session.UserSid)
        {
            _foreignAlertSession = session;
            _alerts.Report(AgentAlertType.AgentError, "foreign-shell", "Una shell non avviata dall'agente e' stata chiusa e sostituita.");
        }

        var watches = new List<IProcessExitWatch>();
        try
        {
            foreach (var pid in pids)
            {
                var watch = _exits.TryWatch(pid);
                if (watch is null)
                {
                    continue;
                }

                watches.Add(watch);
                var outcome = _terminator.TryTerminate(pid, out var win32Error);
                if (outcome == ProcessTerminateOutcome.Terminated)
                {
                    AgentLog.ForeignShellTerminated(_logger, pid, session.SessionId);
                }
                else
                {
                    AgentLog.ProcessTerminateFailed(_logger, pid, Path.GetFileName(_options.ExpandedExecutablePath), outcome, win32Error);
                }
            }

            if (watches.Count == 0)
            {
                return;
            }

            var allExited = Task.WhenAll(watches.Select(w => w.Exited));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var delay = Task.Delay(TimeSpan.FromMilliseconds(_options.ForeignShellExitTimeoutMilliseconds), _time, timeout.Token);
            await Task.WhenAny(allExited, delay).ConfigureAwait(false);
            await timeout.CancelAsync().ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
        }
        finally
        {
            foreach (var watch in watches)
            {
                watch.Dispose();
            }
        }
    }

    private async Task<LaunchedProcess?> TryStartAsync(string path, ClientSession session, CancellationToken stoppingToken)
    {
        try
        {
            var launched = await _launcher.StartAsync(session, path, null, null, stoppingToken).ConfigureAwait(false);
            _startFailureReported = false;
            return launched;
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

    private async Task<bool> WaitForExitOrSessionChangeAsync(Task exit, int pid, ClientSession session, CancellationToken stoppingToken)
    {
        while (true)
        {
            var signal = Volatile.Read(ref _sessionChanged);
            var finished = await Task.WhenAny(exit, signal.Task).WaitAsync(stoppingToken).ConfigureAwait(false);
            if (finished == exit)
            {
                return true;
            }

            Interlocked.CompareExchange(ref _sessionChanged, NewSignal(), signal);
            if (_sessions.Current is not { } current || current.SessionId != session.SessionId || current.UserSid != session.UserSid)
            {
                // Il PID si azzera subito nel chiamante, prima di seguire la nuova sessione.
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
