using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Underdome.Agent.Catalog;
using Underdome.Agent.Connection;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Shell;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;
using AccessRequestChangedMessage = Underdome.Contracts.Shell.AccessRequestChanged;
using ShowMessageMessage = Underdome.Contracts.Shell.ShowMessage;
using StateChangedMessage = Underdome.Contracts.Shell.StateChanged;

namespace Underdome.Agent.Pipes;

/// <summary>
/// Coda in uscita verso una shell collegata (piano 041, par. 5.7): al massimo <see cref="Capacity"/> messaggi; se la shell
/// è lenta si scartano prima i <c>sessionTick</c> più vecchi, poi i messaggi più vecchi.
/// </summary>
// Req: NF-03, TR-07
internal sealed class ShellOutbox : IDisposable
{
    public const int Capacity = 100;

    private readonly LinkedList<ShellMessage> _queue = new();
    private readonly SemaphoreSlim _available = new(0);
    private readonly Lock _lock = new();

    /// <summary>Messaggi scartati per coda piena (diagnostica e test).</summary>
    public int Dropped { get; private set; }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _queue.Count;
            }
        }
    }

    public void Enqueue(ShellMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var added = true;
        lock (_lock)
        {
            if (_queue.Count >= Capacity)
            {
                var victim = _queue.First;
                for (var node = _queue.First; node is not null; node = node.Next)
                {
                    if (node.Value is SessionTickNotification)
                    {
                        victim = node;
                        break;
                    }
                }

                _queue.Remove(victim!);
                Dropped++;
                added = false;
            }

            _queue.AddLast(message);
        }

        // Un nodo rimosso e uno aggiunto: il conteggio del semaforo resta giusto.
        if (added)
        {
            _available.Release();
        }
    }

    public void Dispose() => _available.Dispose();

    public async Task<ShellMessage> DequeueAsync(CancellationToken cancellationToken)
    {
        await _available.WaitAsync(cancellationToken).ConfigureAwait(false);
        lock (_lock)
        {
            var message = _queue.First!.Value;
            _queue.RemoveFirst();
            return message;
        }
    }
}

/// <summary>
/// Notifiche dall'agente alla shell collegata alla pipe (piano 041, par. 5.7; sostituisce il provvisorio del 038). Con la
/// shell scollegata le notifiche si scartano, tranne il messaggio del gestore che resta in attesa (<see cref="PendingMessageStore"/>).
/// Inoltra anche connettività (<see cref="IServerLink.ConnectivityChanged"/>) e catalogo (<see cref="ICatalogStore.CatalogUpdated"/>);
/// una configurazione che cambia la fotografia (<see cref="ServerDataStore.ShellConfigChanged"/>, per esempio i dispositivi di
/// input esclusi) diventa un <c>catalogChanged</c> con la versione corrente, così il frontend rilegge la fotografia (piano 058).
/// </summary>
// Req: CV-03, AG-03, FE-09, TR-07, FE-07
internal sealed class ShellNotifier : IShellNotifier, IHostedService
{
    private readonly IServerLink _link;
    private readonly ICatalogStore _catalog;
    private readonly ServerDataStore _serverData;
    private readonly ILogger<ShellNotifier> _logger;
    private ShellOutbox? _outbox;

    public ShellNotifier(IServerLink link, ICatalogStore catalog, ServerDataStore serverData, ILogger<ShellNotifier> logger)
    {
        _link = link;
        _catalog = catalog;
        _serverData = serverData;
        _logger = logger;
    }

    /// <summary>Richiesta di una stima immediata (consumata da <c>SessionTickProducer</c>).</summary>
    public event EventHandler? TickRequested;

    public bool IsShellConnected => Volatile.Read(ref _outbox) is not null;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _link.ConnectivityChanged += OnConnectivityChanged;
        _catalog.CatalogUpdated += OnCatalogUpdated;
        _serverData.ShellConfigChanged += OnShellConfigChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _link.ConnectivityChanged -= OnConnectivityChanged;
        _catalog.CatalogUpdated -= OnCatalogUpdated;
        _serverData.ShellConfigChanged -= OnShellConfigChanged;
        return Task.CompletedTask;
    }

    /// <summary>Shell collegata dopo la stretta di mano: da qui riceve le notifiche.</summary>
    public void Attach(ShellOutbox outbox) => Volatile.Write(ref _outbox, outbox);

    /// <summary>Shell scollegata (solo se è ancora quella collegata).</summary>
    public void Detach(ShellOutbox outbox) => Interlocked.CompareExchange(ref _outbox, null, outbox);

    public void StateChanged(StationState state, Guid? sessionId) => Send(new StateChanged(state, sessionId));

    public void AccessRequestChanged(AccessRequestStatus status) => Send(new AccessRequestChanged(status));

    public bool ShowMessage(ShowMessage message) => Send(message);

    public void SessionTickRequested() => TickRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Accoda verso la shell collegata; falso (e log <c>Debug</c>) se nessuna shell è collegata.</summary>
    public bool Send(ShellMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (Volatile.Read(ref _outbox) is not { } outbox)
        {
            var type = TypeOf(message);
            AgentLog.ShellNotificationDropped(_logger, type);

            return false;
        }

        outbox.Enqueue(message);
        return true;
    }

    private static string TypeOf(ShellMessage message) => message switch
    {
        StateChangedMessage => ShellMessageTypes.StateChanged,
        AccessRequestChangedMessage => ShellMessageTypes.AccessRequestChanged,
        ShowMessageMessage => ShellMessageTypes.ShowMessage,
        ConnectivityChanged => ShellMessageTypes.ConnectivityChanged,
        CatalogChangedNotification => ShellMessageTypes.CatalogChanged,
        SessionTickNotification => ShellMessageTypes.SessionTick,
        LaunchProgress => ShellMessageTypes.LaunchProgress,
        ForegroundChanged => ShellMessageTypes.ForegroundChanged,
        _ => message.GetType().Name,
    };

    private void OnConnectivityChanged(object? sender, EventArgs e) => Send(new ConnectivityChanged(_link.IsOnline));

    private void OnCatalogUpdated(object? sender, CatalogChangeKind kind) => Send(new CatalogChangedNotification(_catalog.Version));

    private void OnShellConfigChanged(object? sender, Contracts.Agents.StationConfig config) => Send(new CatalogChangedNotification(_catalog.Version));
}
