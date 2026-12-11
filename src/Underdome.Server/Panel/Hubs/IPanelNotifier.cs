using Underdome.Server.Sessions;

namespace Underdome.Server.Panel.Hubs;

/// <summary>
/// Notificatore in tempo reale verso i client connessi a <c>/hubs/panel</c> (piano 017, par. 5.1).
/// Le chiamate vanno eseguite solo dopo il commit della transazione di database; eventuali errori di invio
/// sono loggati come <c>Warning</c> e non fanno mai fallire la transazione.
/// </summary>
// Req: PN-01, PN-02, PN-03, PN-05, NF-02
public interface IPanelNotifier
{
    Task NotifyStationChangedAsync(Guid stationId, CancellationToken cancellationToken = default);

    Task NotifyAccessRequestCreatedAsync(AccessRequestView request, CancellationToken cancellationToken = default);

    Task NotifyAccessRequestResolvedAsync(AccessRequestResolutionView resolution, CancellationToken cancellationToken = default);

    Task NotifySessionClosedAsync(BillView bill, CancellationToken cancellationToken = default);

    Task NotifyAlertRaisedAsync(AlertView alert, CancellationToken cancellationToken = default);

    Task NotifyAlertAcknowledgedAsync(Guid alertId, Guid acknowledgedBy, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken = default);

    Task NotifyCommandStatusChangedAsync(CommandStatusView command, CancellationToken cancellationToken = default);

    Task NotifyCatalogUpdatedAsync(long catalogVersion, CancellationToken cancellationToken = default);
}

/// <summary>Implementazione vuota predefinita per i test unitari isolati che non registrano l'hub del pannello.</summary>
public sealed class NoOpPanelNotifier : IPanelNotifier
{
    public static NoOpPanelNotifier Instance { get; } = new();

    public Task NotifyStationChangedAsync(Guid stationId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task NotifyAccessRequestCreatedAsync(AccessRequestView request, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task NotifyAccessRequestResolvedAsync(AccessRequestResolutionView resolution, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task NotifySessionClosedAsync(BillView bill, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task NotifyAlertRaisedAsync(AlertView alert, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task NotifyAlertAcknowledgedAsync(Guid alertId, Guid acknowledgedBy, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task NotifyCommandStatusChangedAsync(CommandStatusView command, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task NotifyCatalogUpdatedAsync(long catalogVersion, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
