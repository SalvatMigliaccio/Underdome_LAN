using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Shell;

/// <summary>
/// Notifiche dall'agente alla shell (piano 038, par. 5.5). L'implementazione vera e' la pipe del piano 041; fino ad allora
/// <see cref="NullShellNotifier"/> scarta e registra a livello <c>Debug</c>.
/// </summary>
// Req: CV-03, AG-03
internal interface IShellNotifier
{
    /// <summary>Vero se una shell e' collegata e riceve le notifiche.</summary>
    bool IsShellConnected { get; }

    void StateChanged(StationState state, Guid? sessionId);

    void AccessRequestChanged(AccessRequestStatus status);

    /// <summary>Consegna il messaggio del gestore; falso se nessuna shell lo ha ricevuto.</summary>
    bool ShowMessage(ShowMessage message);

    /// <summary>Chiede di ricalcolare e inviare tempo e importo stimati (piano 041).</summary>
    void SessionTickRequested();
}

/// <summary>Provvisorio fino al piano 041: nessuna shell collegata, le notifiche si scartano (log <c>Debug</c>).</summary>
internal sealed class NullShellNotifier : IShellNotifier
{
    private readonly ILogger<NullShellNotifier> _logger;

    public NullShellNotifier(ILogger<NullShellNotifier> logger)
    {
        _logger = logger;
    }

    public bool IsShellConnected => false;

    public void StateChanged(StationState state, Guid? sessionId) => AgentLog.ShellNotificationDropped(_logger, ShellMessageTypes.StateChanged);

    public void AccessRequestChanged(AccessRequestStatus status) => AgentLog.ShellNotificationDropped(_logger, ShellMessageTypes.AccessRequestChanged);

    public bool ShowMessage(ShowMessage message)
    {
        AgentLog.ShellNotificationDropped(_logger, ShellMessageTypes.ShowMessage);
        return false;
    }

    public void SessionTickRequested() => AgentLog.ShellNotificationDropped(_logger, ShellMessageTypes.SessionTick);
}

/// <summary>
/// Messaggio del gestore in attesa di una shell collegata (piano 038, par. 5.2 <c>ShowMessage</c>): uno solo (l'ultimo),
/// valido per <c>Agent:Messages:PendingTtlMinutes</c>. Solo in memoria.
/// </summary>
// Req: AG-03
internal sealed class PendingMessageStore
{
    private readonly TimeProvider _time;
    private readonly TimeSpan _ttl;
    private readonly Lock _lock = new();
    private ShowMessage? _message;
    private DateTimeOffset _expiresAt;

    public PendingMessageStore(TimeProvider time, IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _time = time;
        _ttl = TimeSpan.FromMinutes(options.Value.Messages.PendingTtlMinutes);
    }

    public void Set(ShowMessage message)
    {
        lock (_lock)
        {
            _message = message;
            _expiresAt = _time.GetUtcNow() + _ttl;
        }
    }

    /// <summary>Il messaggio in attesa se non scaduto (lo legge la fotografia del piano 041).</summary>
    public ShowMessage? Peek()
    {
        lock (_lock)
        {
            if (_message is not null && _time.GetUtcNow() >= _expiresAt)
            {
                _message = null;
            }

            return _message;
        }
    }

    /// <summary>Consegnato a una shell: non serve piu'.</summary>
    public ShowMessage? Take()
    {
        lock (_lock)
        {
            var message = Peek();
            _message = null;
            return message;
        }
    }
}

/// <summary>
/// Ogni cambio dello stato locale arriva alla shell (piano 038, par. 5.5): stato e sessione con <c>StateChanged</c>, stato
/// della richiesta di accesso con <c>AccessRequestChanged</c> (CV-03), sessione o pausa cambiate con una richiesta di
/// <c>SessionTick</c>.
/// </summary>
// Req: CV-03, AG-03
internal sealed class ShellStateBridge : IHostedService
{
    private readonly ILocalStateStore _state;
    private readonly IShellNotifier _notifier;

    public ShellStateBridge(ILocalStateStore state, IShellNotifier notifier)
    {
        _state = state;
        _notifier = notifier;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _state.StateChanged += OnStateChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _state.StateChanged -= OnStateChanged;
        return Task.CompletedTask;
    }

    internal static AccessRequestStatus ToShell(LocalAccessRequestStatus status) => status switch
    {
        LocalAccessRequestStatus.Pending => AccessRequestStatus.Pending,
        LocalAccessRequestStatus.Rejected => AccessRequestStatus.Rejected,
        LocalAccessRequestStatus.Expired => AccessRequestStatus.Expired,
        LocalAccessRequestStatus.Cancelled => AccessRequestStatus.Cancelled,
        LocalAccessRequestStatus.Accepted => AccessRequestStatus.Accepted,
        _ => AccessRequestStatus.None,
    };

    internal void OnStateChanged(object? sender, LocalStateChangedEventArgs e)
    {
        var previous = e.Previous;
        var current = e.Current;
        if (previous.State != current.State || previous.OpenSessionId != current.OpenSessionId)
        {
            _notifier.StateChanged(current.State, current.OpenSessionId);
        }

        if (previous.AccessRequestStatus != current.AccessRequestStatus)
        {
            _notifier.AccessRequestChanged(ToShell(current.AccessRequestStatus));
        }

        if (previous.OpenSessionId != current.OpenSessionId
            || previous.IsPaused != current.IsPaused
            || previous.TimeStartedAt != current.TimeStartedAt)
        {
            _notifier.SessionTickRequested();
        }
    }
}
