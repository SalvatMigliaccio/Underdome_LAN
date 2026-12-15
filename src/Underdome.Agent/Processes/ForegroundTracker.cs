using Underdome.Agent.Connection;
using Underdome.Agent.Pipes;
using Underdome.Agent.Shell;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;

namespace Underdome.Agent.Processes;

/// <summary>
/// Primo piano e heartbeat (piano 044, par. 5.3; sostituisce il provvisorio del 041 e il <c>NullRuntimeStatusProvider</c> del 037).
/// Il pid riportato dalla shell vale solo se è nella sessione del cliente (fotografia del monitor) o è la shell stessa:
/// <list type="bullet">
/// <item>shell → <c>Underdome</c>; processo di una voce → nome della voce; altro processo del cliente → nome dell'immagine
///   (al massimo 64 caratteri); pid sconosciuto o di un'altra sessione → nessuna app (e nessuna notifica alla shell);</item>
/// <item><c>RunningCatalogItemId</c>: voce <c>Game</c> in primo piano, altrimenti la prima <c>Game</c> in esecuzione,
///   altrimenti la prima voce in esecuzione;</item>
/// <item><c>foregroundChanged</c> alla shell solo quando cambia.</item>
/// </list>
/// Il pid si riesamina dopo ogni giro del monitor: un gioco appena aperto viene riconosciuto al giro successivo.
/// </summary>
// Req: AG-04, FE-04, AG-09
internal sealed class ForegroundTracker : IForegroundTracker, IRuntimeStatusProvider, IDisposable
{
    /// <summary>Nome mostrato quando in primo piano c'è la shell.</summary>
    public const string ShellAppName = "Underdome";

    /// <summary>Lunghezza massima del nome dell'immagine nell'heartbeat.</summary>
    public const int MaxAppNameLength = 64;

    private readonly RunningProcessView _view;
    private readonly ConnectedShellProcess _shell;
    private readonly IShellNotifier _notifier;
    private readonly Lock _lock = new();
    private int? _reportedProcessId;
    private bool _hasReport;
    private string? _foregroundApp;
    private Guid? _runningItemId;
    private ForegroundChanged? _lastSent;

    public ForegroundTracker(RunningProcessView view, ConnectedShellProcess shell, IShellNotifier notifier)
    {
        _view = view;
        _shell = shell;
        _notifier = notifier;
        _view.Updated += OnScan;
    }

    public string? ForegroundApp
    {
        get
        {
            lock (_lock)
            {
                return _foregroundApp;
            }
        }
    }

    public Guid? RunningCatalogItemId
    {
        get
        {
            lock (_lock)
            {
                return _runningItemId;
            }
        }
    }

    public void OnForegroundReport(int? processId)
    {
        lock (_lock)
        {
            _reportedProcessId = processId is > 0 ? processId : null;
            _hasReport = true;
        }

        Recompute(_view.Current);
    }

    public void Dispose() => _view.Updated -= OnScan;

    private void OnScan(object? sender, RunningProcessSnapshot snapshot) => Recompute(snapshot);

    private void Recompute(RunningProcessSnapshot snapshot)
    {
        ForegroundChanged? toSend = null;
        lock (_lock)
        {
            var pid = _reportedProcessId;
            ForegroundChanged? state;
            string? app;
            Guid? foregroundGame = null;
            if (pid is null)
            {
                // Nessuna finestra in primo piano; prima del primo rapporto della shell non si notifica nulla.
                app = null;
                state = _hasReport ? new ForegroundChanged(false, false, null) : null;
            }
            else if (pid == _shell.ProcessId)
            {
                app = ShellAppName;
                state = new ForegroundChanged(true, false, null);
            }
            else if (snapshot.Processes.TryGetValue(pid.Value, out var process))
            {
                var item = process.Item?.Item;
                app = item?.Name ?? Truncate(process.ImageName);
                var isGame = item?.Kind == CatalogItemKind.Game;
                foregroundGame = isGame ? item!.Id : null;
                state = new ForegroundChanged(false, isGame, item?.Id);
            }
            else
            {
                // Processo di un'altra sessione o non ancora visto: niente di affidabile da dire.
                app = null;
                state = null;
            }

            _foregroundApp = app;
            _runningItemId = foregroundGame
                ?? snapshot.Running.FirstOrDefault(r => r.Item.Item.Kind == CatalogItemKind.Game)?.Item.Item.Id
                ?? (snapshot.Running.Count > 0 ? snapshot.Running[0].Item.Item.Id : null);
            if (state is not null && state != _lastSent)
            {
                _lastSent = state;
                toSend = state;
            }
        }

        if (toSend is not null && !_notifier.Send(toSend))
        {
            // Nessuna shell collegata: alla prossima occasione si rimanda.
            lock (_lock)
            {
                if (_lastSent == toSend)
                {
                    _lastSent = null;
                }
            }
        }
    }

    private static string Truncate(string name) => name.Length <= MaxAppNameLength ? name : name[..MaxAppNameLength];
}
