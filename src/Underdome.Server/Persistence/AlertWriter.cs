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
internal sealed class AlertWriter : IAlertWriter
{
    private readonly UnderdomeDbContext _db;
    private readonly TimeProvider _time;

    public AlertWriter(UnderdomeDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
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
        return alert.Id;
    }
}
