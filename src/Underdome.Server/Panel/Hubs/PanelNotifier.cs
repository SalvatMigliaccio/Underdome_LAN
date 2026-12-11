using Microsoft.AspNetCore.SignalR;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;

namespace Underdome.Server.Panel.Hubs;

/// <summary>Implementazione SignalR di <see cref="IPanelNotifier"/> su <see cref="PanelHub"/> (piano 017, par. 5.1).</summary>
// Req: PN-01, PN-02, PN-03, PN-05, NF-02
public sealed class PanelNotifier : IPanelNotifier
{
    private readonly IHubContext<PanelHub, IPanelClient> _hub;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PanelNotifier> _logger;

    public PanelNotifier(
        IHubContext<PanelHub, IPanelClient> hub,
        IServiceScopeFactory scopes,
        ILogger<PanelNotifier> logger)
    {
        _hub = hub;
        _scopes = scopes;
        _logger = logger;
    }

    public async Task NotifyStationChangedAsync(Guid stationId, CancellationToken cancellationToken = default)
    {
        try
        {
            var scope = _scopes.CreateAsyncScope();
            PanelStationView? view;
            await using (scope.ConfigureAwait(false))
            {
                var queries = scope.ServiceProvider.GetRequiredService<IPanelStationQueries>();
                view = await queries.GetStationAsync(stationId, cancellationToken).ConfigureAwait(false);
            }

            if (view is null)
            {
                return;
            }

            await _hub.Clients.All.StationChanged(view).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Errore di invio SignalR: mai far fallire la transazione di database.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            PanelLog.NotificationFailed(_logger, nameof(IPanelClient.StationChanged), ex);
        }
    }

    public Task NotifyAccessRequestCreatedAsync(AccessRequestView request, CancellationToken cancellationToken = default)
        => SendSafeAsync(nameof(IPanelClient.AccessRequestCreated), () => _hub.Clients.All.AccessRequestCreated(request));

    public Task NotifyAccessRequestResolvedAsync(AccessRequestResolutionView resolution, CancellationToken cancellationToken = default)
        => SendSafeAsync(nameof(IPanelClient.AccessRequestResolved), () => _hub.Clients.All.AccessRequestResolved(resolution));

    public Task NotifySessionClosedAsync(BillView bill, CancellationToken cancellationToken = default)
        => SendSafeAsync(nameof(IPanelClient.SessionClosed), () => _hub.Clients.All.SessionClosed(bill));

    public Task NotifyAlertRaisedAsync(AlertView alert, CancellationToken cancellationToken = default)
        => SendSafeAsync(nameof(IPanelClient.AlertRaised), () => _hub.Clients.All.AlertRaised(alert));

    public Task NotifyAlertAcknowledgedAsync(
        Guid alertId,
        Guid acknowledgedBy,
        DateTimeOffset acknowledgedAt,
        CancellationToken cancellationToken = default)
        => SendSafeAsync(
            nameof(IPanelClient.AlertAcknowledged),
            () => _hub.Clients.All.AlertAcknowledged(alertId, acknowledgedBy, acknowledgedAt));

    public Task NotifyCommandStatusChangedAsync(CommandStatusView command, CancellationToken cancellationToken = default)
        => SendSafeAsync(nameof(IPanelClient.CommandStatusChanged), () => _hub.Clients.All.CommandStatusChanged(command));

    public Task NotifyCatalogUpdatedAsync(long catalogVersion, CancellationToken cancellationToken = default)
        => SendSafeAsync(nameof(IPanelClient.CatalogUpdated), () => _hub.Clients.All.CatalogUpdated(catalogVersion));

    private async Task SendSafeAsync(string eventName, Func<Task> send)
    {
        try
        {
            await send().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Errore di invio SignalR: mai far fallire la transazione di database.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            PanelLog.NotificationFailed(_logger, eventName, ex);
        }
    }
}
