using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Tests.Support;

/// <summary>
/// Voci del catalogo per i test: dal piano 035 il tempo parte solo per una voce <c>Game</c> abilitata e assegnata
/// alla postazione (TR-03). Le voci si scrivono direttamente nel database, senza cambiare la versione del catalogo.
/// </summary>
// Req: TR-03
internal static class CatalogSeed
{
    /// <summary>Voce <c>Game</c> usata per default da <c>SessionTestHelpers.Game</c>.</summary>
    public static readonly Guid DefaultGameId = Guid.Parse("0000035a-0000-7000-8000-000000000001");

    /// <summary>Crea (se manca) la voce <see cref="DefaultGameId"/> di tipo Game e la assegna alle postazioni indicate.</summary>
    public static Task<Guid> AddGameAsync(UnderdomeServerFactory factory, params Guid[] stationIds)
        => AddItemAsync(factory, DefaultGameId, CatalogItemKind.Game, stationIds);

    /// <summary>Crea (se manca) una voce e la assegna alle postazioni indicate; le assegnazioni già presenti si saltano.</summary>
    public static async Task<Guid> AddItemAsync(
        UnderdomeServerFactory factory,
        Guid id,
        CatalogItemKind kind,
        IReadOnlyCollection<Guid> stationIds,
        bool isEnabled = true,
        IReadOnlyList<string>? matchers = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
        return await AddItemAsync(db, id, kind, stationIds, isEnabled, matchers);
    }

    /// <summary>Come sopra, su un contesto già aperto.</summary>
    public static async Task<Guid> AddItemAsync(
        UnderdomeDbContext db,
        Guid id,
        CatalogItemKind kind,
        IReadOnlyCollection<Guid> stationIds,
        bool isEnabled = true,
        IReadOnlyList<string>? matchers = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(stationIds);

        if (!await db.CatalogItems.AnyAsync(i => i.Id == id))
        {
            var name = kind switch
            {
                CatalogItemKind.Game => "Valorant",
                CatalogItemKind.Launcher => "Steam",
                _ => "Discord",
            };
            db.CatalogItems.Add(new CatalogItem
            {
                Id = id,
                Name = name + " " + id.ToString("N")[..6],
                Kind = kind,
                Launcher = CatalogLauncher.None,
                LaunchCommand = @"C:\Games\" + name + ".exe",
                ExecutableMatchersJson = JsonSerializer.Serialize(matchers ?? [name.ToLowerInvariant() + ".exe"]),
                Description = string.Empty,
                Row = kind == CatalogItemKind.Game ? "games" : "apps",
                IsEnabled = isEnabled,
            });
        }

        foreach (var stationId in stationIds.Distinct())
        {
            if (!await db.CatalogAssignments.AnyAsync(a => a.CatalogItemId == id && a.StationId == stationId))
            {
                db.CatalogAssignments.Add(new CatalogAssignment { CatalogItemId = id, StationId = stationId });
            }
        }

        await db.SaveChangesAsync();
        return id;
    }
}
