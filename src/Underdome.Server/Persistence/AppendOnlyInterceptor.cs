using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence;

/// <summary>
/// Rifiuta prima del salvataggio ogni modifica o cancellazione di eventi e registro (piano 009, par. 5.4).
/// I trigger SQLite della migrazione iniziale coprono anche l'SQL scritto a mano.
/// </summary>
// Req: CV-01, NF-06
public sealed class AppendOnlyInterceptor : SaveChangesInterceptor
{
    /// <summary>Senza stato: un'unica istanza basta per tutti i contesti.</summary>
    public static AppendOnlyInterceptor Instance { get; } = new();

    private AppendOnlyInterceptor()
    {
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Check(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Check(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static void Check(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var violation = context.ChangeTracker.Entries()
            .FirstOrDefault(e => e.Entity is IAppendOnlyEntity
                && e.State is EntityState.Modified or EntityState.Deleted);
        if (violation is not null)
        {
            throw new InvalidOperationException(
                $"append-only: {violation.Metadata.ClrType.Name} non si puo' modificare ne' cancellare (CV-01, NF-06).");
        }
    }
}
