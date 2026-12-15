using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Lifecycle;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Connection;

/// <summary>Segnalazioni al gestore (piano 037, par. 5.7): mai segreti nel messaggio, al massimo 500 caratteri.</summary>
// Req: AG-04, PN-05
internal interface IAlertReporter
{
    /// <summary>Crea un avviso con un <c>AlertId</c> nuovo e lo mette in coda (inviato appena il server c'e').</summary>
    AgentAlert Report(AgentAlertType type, string? code, string? message);
}

/// <summary>
/// Coda degli avvisi in memoria: al massimo <c>Agent:Alerts:MaxQueuedOffline</c> (50), i piu' vecchi scartati con un
/// <c>Warning</c>. L'invio lo fa <see cref="AlertSender"/>; un avviso esce dalla coda solo dopo l'invio riuscito
/// (il server scarta i duplicati per <c>AlertId</c>).
/// </summary>
internal sealed class AlertQueue : IAlertReporter
{
    public const int MaxMessageLength = 500;

    private readonly IAgentClock _clock;
    private readonly int _capacity;
    private readonly ILogger<AlertQueue> _logger;
    private readonly Lock _lock = new();
    private readonly LinkedList<AgentAlert> _queue = new();

    public AlertQueue(IAgentClock clock, IOptions<AgentOptions> options, ILogger<AlertQueue> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _clock = clock;
        _capacity = options.Value.Alerts.MaxQueuedOffline;
        _logger = logger;
    }

    public event EventHandler? AlertQueued;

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

    public AgentAlert Report(AgentAlertType type, string? code, string? message)
    {
        var trimmed = message is { Length: > MaxMessageLength } ? message[..MaxMessageLength] : message;
        var alert = new AgentAlert(Guid.NewGuid(), type, _clock.UtcNow, code, trimmed);
        AgentAlert? dropped = null;
        lock (_lock)
        {
            _queue.AddLast(alert);
            if (_queue.Count > _capacity)
            {
                dropped = _queue.First!.Value;
                _queue.RemoveFirst();
            }
        }

        if (dropped is not null)
        {
            AgentLog.AlertDropped(_logger, _capacity, dropped.Type);
        }

        AlertQueued?.Invoke(this, EventArgs.Empty);
        return alert;
    }

    public AgentAlert? Peek()
    {
        lock (_lock)
        {
            return _queue.First?.Value;
        }
    }

    public void Remove(AgentAlert alert)
    {
        lock (_lock)
        {
            _queue.Remove(alert);
        }
    }
}
