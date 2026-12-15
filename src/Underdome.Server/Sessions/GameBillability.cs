using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Server.Persistence;

namespace Underdome.Server.Sessions;

/// <summary>
/// Classificazione di un avvio dichiarato dall'agente: fa partire il tempo solo una voce del catalogo di tipo
/// <see cref="CatalogItemKind.Game"/>, abilitata e assegnata alla postazione (TR-03, Q29, Q63, Q74; piano 035, par. 5.1).
/// Il server non si fida dell'agente (SC-13): usa il catalogo al momento dell'ingestione, anche per gli eventi tardivi.
/// </summary>
// Req: TR-03, SC-13, D-07
internal static class GameBillability
{
    /// <summary>Evento senza voce del catalogo.</summary>
    public const string NoCatalogItem = "no-catalog-item";

    /// <summary>Voce inesistente o disabilitata.</summary>
    public const string UnknownItem = "unknown-item";

    /// <summary>Voce di tipo launcher o app.</summary>
    public const string NotAGame = "not-a-game";

    /// <summary>Voce non assegnata alla postazione.</summary>
    public const string NotAssigned = "not-assigned";

    /// <summary>Restituisce null se l'avvio è fatturabile, altrimenti il motivo. Una sola query.</summary>
    public static async Task<string?> GetNotBillableReasonAsync(
        UnderdomeDbContext db,
        Guid stationId,
        Guid? catalogItemId,
        CancellationToken cancellationToken)
    {
        if (catalogItemId is not { } itemId)
        {
            return NoCatalogItem;
        }

        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == itemId)
            .Select(i => new
            {
                i.IsEnabled,
                i.Kind,
                Assigned = db.CatalogAssignments.Any(a => a.CatalogItemId == i.Id && a.StationId == stationId),
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (item is null || !item.IsEnabled)
        {
            return UnknownItem;
        }

        if (item.Kind != CatalogItemKind.Game)
        {
            return NotAGame;
        }

        return item.Assigned ? null : NotAssigned;
    }
}
