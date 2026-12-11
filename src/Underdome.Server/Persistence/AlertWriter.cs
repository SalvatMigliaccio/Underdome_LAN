using Microsoft.EntityFrameworkCore;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence;

/// <summary>Crea un avviso per il pannello. Salva sul contesto della richiesta (stessa transazione
/// delle modifiche in sospeso).</summary>
public interface IAlertWriter
{
    Task<Guid> RaiseAsync(
        AlertType type,
        Guid? stationId = null,
        Guid? sessionId = null,
        object? details = null,
        CancellationToken cancellationToken = default);
}

// Req: PN-05, SC-10, TR-06, WL-03 - mai PIN, token, codici o credenziali in details.
public sealed class AlertWriter : IAlertWriter
{
    private readonly UnderdomeDbContext _db;
    private readonly TimeProvider _time;
    private readonly IPanelNotifier _panelNotifier;

    public AlertWriter(UnderdomeDbContext db, TimeProvider time, IPanelNotifier? panelNotifier = null)
    {
        _db = db;
        _time = time;
        _panelNotifier = panelNotifier ?? NoOpPanelNotifier.Instance;
    }

    public async Task<Guid> RaiseAsync(
        AlertType type,
        Guid? stationId = null,
        Guid? sessionId = null,
        object? details = null,
        CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var alert = new Alert
        {
            Id = Guid.CreateVersion7(now),
            Type = type,
            StationId = stationId,
            SessionId = sessionId,
            CreatedAt = now,
            DetailsJson = JsonDefaults.Serialize(details),
        };
        _db.Alerts.Add(alert);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Notifica il pannello solo se non c'e' una transazione esterna aperta (piano 017, par. 8).
        if (_db.Database.CurrentTransaction is null)
        {
            int? stationNumber = null;
            if (stationId is { } sid)
            {
                stationNumber = await _db.Stations.AsNoTracking()
                    .Where(s => s.Id == sid)
                    .Select(s => (int?)s.Number)
                    .SingleOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            await _panelNotifier.NotifyAlertRaisedAsync(
                new AlertView(alert.Id, alert.Type, alert.StationId, stationNumber, alert.SessionId, alert.CreatedAt, null, null, alert.DetailsJson),
                cancellationToken).ConfigureAwait(false);

            if (stationId is { } notifyStationId)
            {
                await _panelNotifier.NotifyStationChangedAsync(notifyStationId, cancellationToken).ConfigureAwait(false);
            }
        }

        return alert.Id;
    }
}
