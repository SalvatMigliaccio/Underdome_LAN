using Underdome.Domain.Stations;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence;

/// <summary>Scrive una voce del registro (sola aggiunta). Salva sul contesto della richiesta:
/// le modifiche gia' in sospeso sullo stesso contesto finiscono nella stessa transazione.</summary>
public interface IAuditWriter
{
    Task<Guid> WriteAsync(
        Actor actor,
        string action,
        string? targetType = null,
        string? targetId = null,
        object? details = null,
        CancellationToken cancellationToken = default);
}

// Req: NF-06, CV-01 - mai PIN, token, codici o credenziali in details.
internal sealed class AuditWriter : IAuditWriter
{
    private readonly UnderdomeDbContext _db;
    private readonly TimeProvider _time;

    public AuditWriter(UnderdomeDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    public async Task<Guid> WriteAsync(
        Actor actor,
        string action,
        string? targetType = null,
        string? targetId = null,
        object? details = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        var now = _time.GetUtcNow();
        var entry = new AuditEntry
        {
            Id = Guid.CreateVersion7(now),
            OccurredAt = now,
            ActorType = actor.Type,
            ActorId = actor.Id,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            DetailsJson = JsonDefaults.Serialize(details),
        };
        _db.AuditEntries.Add(entry);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return entry.Id;
    }
}
