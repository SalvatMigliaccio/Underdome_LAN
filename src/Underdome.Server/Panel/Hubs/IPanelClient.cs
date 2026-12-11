using Underdome.Contracts.Agents;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;

namespace Underdome.Server.Panel.Hubs;

/// <summary>Vista di una richiesta di accesso per API e notifiche real-time (piano 017, par. 5.1 e 5.5; PN-02).</summary>
// Req: PN-02
public sealed record AccessRequestView(
    Guid Id,
    Guid StationId,
    int StationNumber,
    string StationDisplayName,
    DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt,
    AccessRequestStatus Status,
    Guid? HandledBy,
    DateTimeOffset? HandledAt,
    Guid? SessionId);

/// <summary>Notifica di chiusura di una richiesta di accesso (accettata, rifiutata, scaduta o annullata; piano 017, par. 5.1).</summary>
// Req: PN-02
public sealed record AccessRequestResolutionView(
    Guid Id,
    Guid StationId,
    int StationNumber,
    AccessRequestStatus Status,
    Guid? HandledBy,
    DateTimeOffset? HandledAt,
    Guid? SessionId);

/// <summary>Vista di un avviso per API e notifiche real-time (piano 017, par. 5.1 e 5.5; PN-05).</summary>
// Req: PN-05
public sealed record AlertView(
    Guid Id,
    AlertType Type,
    Guid? StationId,
    int? StationNumber,
    Guid? SessionId,
    DateTimeOffset CreatedAt,
    Guid? AcknowledgedBy,
    DateTimeOffset? AcknowledgedAt,
    string? DetailsJson);

/// <summary>Notifica sullo stato di un comando inviato a una postazione (piano 017, par. 5.1; PN-03).</summary>
// Req: PN-03, NF-02
public sealed record CommandStatusView(
    Guid CommandId,
    Guid StationId,
    CommandType Type,
    CommandStatus Status,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? CompletedAt,
    string? ErrorCode);

/// <summary>Contratto tipizzato dei messaggi server -&gt; pannello su <c>/hubs/panel</c> (piano 017, par. 5.1).</summary>
// Req: PN-01, PN-02, PN-03, PN-05, NF-02
public interface IPanelClient
{
    Task StationChanged(PanelStationView station);

    Task AccessRequestCreated(AccessRequestView request);

    Task AccessRequestResolved(AccessRequestResolutionView resolution);

    Task SessionClosed(BillView bill);

    Task AlertRaised(AlertView alert);

    Task AlertAcknowledged(Guid alertId, Guid acknowledgedBy, DateTimeOffset acknowledgedAt);

    Task CommandStatusChanged(CommandStatusView command);

    Task CatalogUpdated(long catalogVersion);
}
