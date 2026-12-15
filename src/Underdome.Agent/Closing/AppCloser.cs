using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Interop;
using Underdome.Agent.Launching;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Pipes;
using Underdome.Agent.Processes;
using Underdome.Agent.Session;
using Underdome.Agent.Shell;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Closing;

/// <summary>Esito di una chiusura: processi selezionati e processi rimasti dopo la terminazione.</summary>
internal readonly record struct AppCloseResult(int Targeted, int Remaining)
{
    public bool Succeeded => Remaining == 0;
}

/// <summary>Esito di una terminazione forzata.</summary>
internal enum ProcessTerminateOutcome
{
    /// <summary><c>TerminateProcess</c> riuscito.</summary>
    Terminated,

    /// <summary>Il processo non esiste piu'.</summary>
    NotFound,

    /// <summary>Accesso negato (es. processo protetto da un anticheat).</summary>
    AccessDenied,

    /// <summary>Altro errore.</summary>
    Failed,
}

/// <summary>Terminazione forzata di un processo (finta nei test).</summary>
// Req: AG-10, AG-11
internal interface IProcessTerminator
{
    /// <param name="processId">Processo da terminare.</param>
    /// <param name="win32Error">Codice Win32 dell'errore, 0 se riuscito.</param>
    ProcessTerminateOutcome TryTerminate(int processId, out int win32Error);
}

/// <summary>
/// <c>OpenProcess(PROCESS_TERMINATE)</c> + <c>TerminateProcess</c> (piano 045, par. 5.2 punto 3; Q64): e' il solo uso del diritto
/// <see cref="ProcessAccessRight.Terminate"/> nell'agente (verifica nei test di architettura). Nessun altro diritto, nessun accesso
/// alla memoria; l'handle si chiude subito.
/// </summary>
// Req: AG-10, AG-11, AG-12
internal sealed class NativeProcessTerminator : IProcessTerminator
{
    private const int ErrorAccessDenied = 5;
    private const int ErrorInvalidParameter = 87;
    private const uint ExitCode = 1;

    public ProcessTerminateOutcome TryTerminate(int processId, out int win32Error)
    {
        using var process = Kernel32.OpenProcess(processId, ProcessAccessRight.Terminate);
        if (process.IsInvalid)
        {
            win32Error = Marshal.GetLastPInvokeError();
            return win32Error switch
            {
                ErrorInvalidParameter => ProcessTerminateOutcome.NotFound,
                ErrorAccessDenied => ProcessTerminateOutcome.AccessDenied,
                _ => ProcessTerminateOutcome.Failed,
            };
        }

        if (Kernel32.TerminateProcess(process, ExitCode))
        {
            win32Error = 0;
            return ProcessTerminateOutcome.Terminated;
        }

        win32Error = Marshal.GetLastPInvokeError();
        return win32Error == ErrorAccessDenied ? ProcessTerminateOutcome.AccessDenied : ProcessTerminateOutcome.Failed;
    }
}

/// <summary>
/// Chiusura delle applicazioni del cliente (piano 045, par. 5.2; sostituisce i provvisori del 038 e del 041):
/// <list type="number">
/// <item>shell collegata → <c>closeWindows(OperationId, pid)</c> (la shell manda <c>WM_CLOSE</c>, Q73) e attesa di
///   <c>closeWindowsDone</c> fino a <c>Agent:Close:ShellAckTimeoutSeconds</c>;</item>
/// <item>attesa dell'uscita fino a <c>Agent:Close:GraceSeconds</c>, controllando solo l'elenco dei processi (nessun handle
///   tenuto aperto sui giochi);</item>
/// <item>processi ancora vivi → terminazione (<see cref="IProcessTerminator"/>); accesso negato o errore → il processo resta,
///   <c>Warning</c>;</item>
/// <item>esito: tutti chiusi → riuscito, altrimenti il numero dei processi rimasti.</item>
/// </list>
/// Una chiusura alla volta. Usi: <c>closeItem</c> dalla shell (risposta subito), <c>CloseApp</c> dal gestore, fine sessione e
/// passo di pulizia <c>CloseClientApplications</c>.
/// </summary>
// Req: AG-10, AG-11, AG-12, AG-05
internal sealed class AppCloser : IClientAppCloser, IAppCloseService, IDisposable
{
    private readonly ILocalStateStore _state;
    private readonly ICatalogStore _catalog;
    private readonly IClientSessionTracker _sessions;
    private readonly IProcessSnapshot _processes;
    private readonly ClosableProcessSelector _selector;
    private readonly LaunchedProcessRegistry _launched;
    private readonly ConnectedShellProcess _shell;
    private readonly IShellNotifier _notifier;
    private readonly IProcessTerminator _terminator;
    private readonly IBackgroundWork _background;
    private readonly TimeProvider _time;
    private readonly TimeSpan _grace;
    private readonly TimeSpan _shellAck;
    private readonly TimeSpan _poll;
    private readonly ILogger<AppCloser> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<int>> _pendingShell = new();

    public AppCloser(
        ILocalStateStore state,
        ICatalogStore catalog,
        IClientSessionTracker sessions,
        IProcessSnapshot processes,
        ClosableProcessSelector selector,
        LaunchedProcessRegistry launched,
        ConnectedShellProcess shell,
        IShellNotifier notifier,
        IProcessTerminator terminator,
        IBackgroundWork background,
        TimeProvider time,
        IOptions<AgentOptions> options,
        ILogger<AppCloser> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _state = state;
        _catalog = catalog;
        _sessions = sessions;
        _processes = processes;
        _selector = selector;
        _launched = launched;
        _shell = shell;
        _notifier = notifier;
        _terminator = terminator;
        _background = background;
        _time = time;
        var close = options.Value.Close;
        _grace = TimeSpan.FromSeconds(close.GraceSeconds);
        _shellAck = TimeSpan.FromSeconds(close.ShellAckTimeoutSeconds);
        _poll = TimeSpan.FromMilliseconds(close.PollIntervalMilliseconds);
        _logger = logger;
    }

    /// <summary>
    /// <c>closeItem</c> dalla shell (par. 5.2): solo in <c>SessionOpen</c>/<c>InGame</c> e per una voce del catalogo. Risponde
    /// <c>Accepted</c> subito (la chiusura dura fino a ~12 s); il risultato si vede da <c>GameStopped</c> e dal primo piano.
    /// </summary>
    public async Task<ClientActionResult> CloseItemAsync(Guid catalogItemId, CancellationToken cancellationToken)
    {
        var local = await _state.GetAsync(cancellationToken).ConfigureAwait(false);
        if (local.State is not (StationState.SessionOpen or StationState.InGame))
        {
            return Reject(catalogItemId, ShellProtocol.ErrorCodes.NotAllowedInState);
        }

        await _catalog.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (_catalog.Find(catalogItemId) is not { } item)
        {
            return Reject(catalogItemId, ShellProtocol.ErrorCodes.UnknownItem);
        }

        _background.Run("close-item", ct => CloseItemNowAsync(item, ct));
        return ClientActionResult.Accepted;
    }

    public void OnCloseWindowsDone(Guid operationId, int windowsSignalled)
    {
        AgentLog.ShellCloseWindowsDone(_logger, operationId, windowsSignalled);
        if (_pendingShell.TryRemove(operationId, out var pending))
        {
            pending.TrySetResult(windowsSignalled);
        }
    }

    /// <summary>Fine sessione (piano 038): chiude tutto.</summary>
    public async Task CloseClientApplicationsAsync(CancellationToken cancellationToken) =>
        await CloseAllAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Chiude i processi di una voce e restituisce l'esito.</summary>
    public async Task<AppCloseResult> CloseItemNowAsync(CachedCatalogItem item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _catalog.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            var catalog = _catalog.Items;
            return await CloseAsync("item", input => _selector.SelectItem(input, catalog, item), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>"Chiudi tutto": voci, launcher noti e processi avviati dall'agente.</summary>
    public async Task<AppCloseResult> CloseAllAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _catalog.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            var catalog = _catalog.Items;
            return await CloseAsync("all", input => _selector.SelectAll(input, catalog), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<AppCloseResult> CloseAsync(
        string scope,
        Func<ClosableSelectionInput, IReadOnlyList<ClosableProcess>> select,
        CancellationToken cancellationToken)
    {
        if (_sessions.Current is not { } session)
        {
            // Nessuna sessione del cliente: nessun processo del cliente da chiudere.
            return new AppCloseResult(0, 0);
        }

        var entries = _processes.Capture();
        _launched.Prune(entries.Select(e => e.ProcessId).ToHashSet());
        var input = new ClosableSelectionInput(
            entries, session.SessionId, _shell.ProcessId, Environment.ProcessId, _launched.Snapshot(), _processes.TryGetImagePath);
        var targets = select(input);
        if (targets.Count == 0)
        {
            return new AppCloseResult(0, 0);
        }

        AgentLog.AppCloseStarted(_logger, scope, targets.Count);

        // 1. WM_CLOSE tramite la shell (Q73).
        await AskShellToCloseAsync(targets, cancellationToken).ConfigureAwait(false);

        // 2. Attesa dell'uscita, solo con l'elenco dei processi.
        var alive = await WaitForExitAsync(targets, session.SessionId, cancellationToken).ConfigureAwait(false);

        // 3. Terminazione dei soli processi rimasti (Q64).
        var remaining = 0;
        foreach (var process in alive)
        {
            var outcome = _terminator.TryTerminate(process.ProcessId, out var error);
            switch (outcome)
            {
                case ProcessTerminateOutcome.Terminated:
                    AgentLog.ProcessTerminated(_logger, process.ProcessId, process.ImageName, (int)_grace.TotalSeconds);
                    break;
                case ProcessTerminateOutcome.NotFound:
                    break;
                default:
                    remaining++;
                    AgentLog.ProcessTerminateFailed(_logger, process.ProcessId, process.ImageName, outcome, error);
                    break;
            }
        }

        // 4. Esito.
        var result = new AppCloseResult(targets.Count, remaining);
        if (result.Succeeded)
        {
            AgentLog.AppCloseCompleted(_logger, scope, targets.Count, targets.Count - alive.Count);
        }
        else
        {
            AgentLog.AppCloseIncomplete(_logger, scope, targets.Count, remaining);
        }

        return result;
    }

    private async Task AskShellToCloseAsync(IReadOnlyList<ClosableProcess> targets, CancellationToken cancellationToken)
    {
        if (!_notifier.IsShellConnected)
        {
            AgentLog.AppCloseShellUnavailable(_logger);
            return;
        }

        var operationId = Guid.NewGuid();
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingShell[operationId] = done;
        try
        {
            if (!_notifier.Send(new CloseWindows(operationId, [.. targets.Select(t => t.ProcessId)])))
            {
                AgentLog.AppCloseShellUnavailable(_logger);
                return;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var delay = Task.Delay(_shellAck, _time, timeout.Token);
            var finished = await Task.WhenAny(done.Task, delay).ConfigureAwait(false);
            await timeout.CancelAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (finished != done.Task)
            {
                AgentLog.AppCloseShellAckTimeout(_logger, operationId, (int)_shellAck.TotalSeconds);
            }
        }
        finally
        {
            _pendingShell.TryRemove(operationId, out _);
        }
    }

    /// <summary>Processi ancora in esecuzione (stesso pid, stesso nome, stessa sessione) allo scadere dell'attesa, o prima se escono tutti.</summary>
    private async Task<IReadOnlyList<ClosableProcess>> WaitForExitAsync(IReadOnlyList<ClosableProcess> targets, int sessionId, CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        while (true)
        {
            var alive = StillRunning(targets, sessionId);
            var elapsed = _time.GetElapsedTime(started);
            if (alive.Count == 0 || elapsed >= _grace)
            {
                return alive;
            }

            var wait = _grace - elapsed < _poll ? _grace - elapsed : _poll;
            await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private List<ClosableProcess> StillRunning(IReadOnlyList<ClosableProcess> targets, int sessionId)
    {
        var running = _processes.Capture()
            .Where(e => e.SessionId == sessionId)
            .ToDictionary(e => e.ProcessId, e => e.ImageName);
        return [.. targets.Where(t => running.TryGetValue(t.ProcessId, out var name) && string.Equals(name, t.ImageName, StringComparison.OrdinalIgnoreCase))];
    }

    private ClientActionResult Reject(Guid catalogItemId, string errorCode)
    {
        AgentLog.AppCloseRejected(_logger, catalogItemId, errorCode);
        return ClientActionResult.Rejected(errorCode);
    }
}
