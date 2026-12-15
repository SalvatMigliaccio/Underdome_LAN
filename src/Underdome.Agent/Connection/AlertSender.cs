using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Underdome.Agent.Hosting;

namespace Underdome.Agent.Connection;

/// <summary>Invia gli avvisi in coda appena il server c'e' (piano 037, par. 5.7): in ordine, uno alla volta.</summary>
// Req: AG-04, PN-05
internal sealed class AlertSender : BackgroundService
{
    private readonly IServerLink _link;
    private readonly AlertQueue _queue;
    private readonly TimeProvider _time;
    private readonly ILogger<AlertSender> _logger;
    private readonly WakeSignal _wake = new();

    public AlertSender(IServerLink link, AlertQueue queue, TimeProvider time, ILogger<AlertSender> logger)
    {
        _link = link;
        _queue = queue;
        _time = time;
        _logger = logger;
        _link.HelloCompleted += (_, _) => _wake.Set();
        _queue.AlertQueued += (_, _) => _wake.Set();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _wake.Set();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(Timeout.InfiniteTimeSpan, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (_link.IsOnline && _queue.Peek() is { } alert)
            {
                try
                {
                    await _link.SendAlertAsync(alert, stoppingToken).ConfigureAwait(false);
                    _queue.Remove(alert);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (HubException ex) when (!string.Equals(ex.Message, Underdome.Contracts.Agents.AgentProtocol.Errors.RateLimited, StringComparison.Ordinal)
                    && !string.Equals(ex.Message, Underdome.Contracts.Agents.AgentProtocol.Errors.HelloRequired, StringComparison.Ordinal))
                {
                    // Rifiutato dal server (es. malformed): non si riprova per non bloccare la coda.
                    AgentLog.AlertSendFailed(_logger, alert.Type, ex.Message);
                    _queue.Remove(alert);
                }
                catch (Exception ex) when (ex is ServerOfflineException or HubException or InvalidOperationException or IOException)
                {
                    // Resta in coda: si riprova al prossimo collegamento.
                    var kind = ex.GetType().Name;
                    AgentLog.AlertSendFailed(_logger, alert.Type, kind);
                    break;
                }
            }
        }
    }
}
