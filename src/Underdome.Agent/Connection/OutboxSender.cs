using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Storage;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Connection;

/// <summary>
/// Invio della coda degli eventi (piano 037, par. 5.5): si sveglia al collegamento, a ogni nuovo evento del journal e
/// ogni <c>Agent:Outbox:RetryIntervalSeconds</c> se restano eventi non confermati; lotti di al massimo
/// <c>Agent:Outbox:MaxBatchSize</c> in ordine di sequenza, un solo invio alla volta. Gli eventi escono dal journal solo
/// con l'<c>EventAck</c>; i rifiutati sono comunque confermati (il server ha avanzato la numerazione).
/// </summary>
// Req: TR-04, NF-04, AG-02
internal sealed class OutboxSender : BackgroundService
{
    private readonly IServerLink _link;
    private readonly IAgentJournal _journal;
    private readonly EventDeliveryTracker _tracker;
    private readonly IEnumerable<IEventRejectionHandler> _rejectionHandlers;
    private readonly AgentOutboxOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<OutboxSender> _logger;
    private readonly WakeSignal _wake = new();
    private int _batchSize;

    public OutboxSender(
        IServerLink link,
        IAgentJournal journal,
        EventDeliveryTracker tracker,
        IEnumerable<IEventRejectionHandler> rejectionHandlers,
        IOptions<AgentOptions> options,
        TimeProvider time,
        ILogger<OutboxSender> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _link = link;
        _journal = journal;
        _tracker = tracker;
        _rejectionHandlers = rejectionHandlers;
        _options = options.Value.Outbox;
        _time = time;
        _logger = logger;
        _batchSize = _options.MaxBatchSize;
        _link.HelloCompleted += (_, _) => _wake.Set();
        _journal.EventAppended += (_, _) => _wake.Set();
    }

    private TimeSpan RetryInterval => TimeSpan.FromSeconds(_options.RetryIntervalSeconds);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var hasPending = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Senza eventi in sospeso si dorme fino al prossimo segnale (nessun polling).
                await _wake.WaitAsync(hasPending ? RetryInterval : Timeout.InfiniteTimeSpan, _time, stoppingToken).ConfigureAwait(false);
                hasPending = await SendPendingAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>Invia finche' ci sono eventi e il server risponde. Restituisce vero se restano eventi non confermati.</summary>
    internal async Task<bool> SendPendingAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var pending = await _journal.GetPendingEventsAsync(0, _batchSize, cancellationToken).ConfigureAwait(false);
            if (pending.Count == 0)
            {
                return false;
            }

            if (!_link.IsOnline)
            {
                return true;
            }

            EventAck ack;
            try
            {
                ack = await _link.ReportEventsAsync(new EventBatch(pending), cancellationToken).ConfigureAwait(false);
            }
            catch (HubException ex) when (string.Equals(ex.Message, AgentProtocol.Errors.BatchTooLarge, StringComparison.Ordinal) && _batchSize > 1)
            {
                _batchSize = Math.Max(1, _batchSize / 2);
                AgentLog.BatchTooLarge(_logger, _batchSize);
                continue;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HubException or ServerOfflineException or InvalidOperationException or IOException or OperationCanceledException)
            {
                // rate-limited o collegamento perso a meta' invio: al prossimo Hello il server dice fin dove ha salvato.
                var kind = ex is HubException ? ex.Message : ex.GetType().Name;
                AgentLog.OutboxSendFailed(_logger, kind, _options.RetryIntervalSeconds);
                return true;
            }

            var previousAcked = (await _journal.GetSequencesAsync(cancellationToken).ConfigureAwait(false)).LastAckedSequence;
            await _journal.AcknowledgeAsync(ack.LastSequence, cancellationToken).ConfigureAwait(false);
            _tracker.OnAcknowledged(pending, ack);
            foreach (var rejection in ack.Rejected)
            {
                var ev = pending.FirstOrDefault(e => e.EventId == rejection.EventId || e.Sequence == rejection.Sequence);
                AgentLog.EventRejected(_logger, rejection.Sequence, ev?.Type ?? AgentEventType.StateChanged, rejection.Reason);
                if (ev is not null)
                {
                    foreach (var handler in _rejectionHandlers)
                    {
                        handler.OnRejected(ev, rejection);
                    }
                }
            }

            AgentLog.EventsAcknowledged(_logger, ack.LastSequence, pending.Count);
            if (ack.LastSequence < pending[^1].Sequence && ack.LastSequence <= previousAcked)
            {
                // Il server non e' andato avanti: si riprova piu' tardi invece di insistere.
                return true;
            }
        }
    }
}
