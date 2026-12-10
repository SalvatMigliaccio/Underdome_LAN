using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence.Seed;

/// <summary>Applica <c>seed.json</c> solo se non esiste alcuna postazione (Q20): dopo il primo avvio
/// la configurazione si cambia dal pannello (M3).</summary>
// Req: NF-09, D-01, D-06
internal static class DatabaseSeeder
{
    /// <summary>Restituisce il numero di postazioni create (0 se il seed non si applica).</summary>
    public static async Task<int> ApplyIfEmptyAsync(
        UnderdomeDbContext db,
        string seedFile,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (await db.Stations.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        var seed = await SeedLoader.LoadAsync(seedFile, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();

        var profiles = new Dictionary<string, StationProfile>(StringComparer.Ordinal);
        foreach (var p in seed.Profiles!)
        {
            var profile = new StationProfile
            {
                Id = Guid.CreateVersion7(now),
                Name = p.Name!,
                OverlayCombo = p.OverlayCombo!,
                ExcludedInputDevicesJson = JsonDefaults.Serialize(p.ExcludedInputDevices ?? []) ?? "[]",
            };
            profiles.Add(profile.Name, profile);
            db.StationProfiles.Add(profile);
        }

        foreach (var s in seed.Stations!)
        {
            var station = new Station
            {
                Id = Guid.CreateVersion7(now),
                Number = s.Number!.Value,
                DisplayName = s.DisplayName!,
                ProfileId = profiles[s.Profile!].Id,
                IsEnabled = true,
                CurrentState = StationState.Off,
                StateVersion = 0,
                LastAgentSequence = 0,
            };
            db.Stations.Add(station);
            db.StationRates.Add(new StationRate
            {
                Id = Guid.CreateVersion7(now),
                StationId = station.Id,
                CentsPerHour = s.CentsPerHour!.Value,
                EffectiveFrom = now,
            });
        }

        var existingKeys = await db.Settings.Select(x => x.Key).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (key, value) in seed.Settings!)
        {
            if (!existingKeys.Contains(key, StringComparer.Ordinal))
            {
                db.Settings.Add(new Setting { Key = key, Value = value, UpdatedAt = now });
            }
        }

        db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.CreateVersion7(now),
            OccurredAt = now,
            ActorType = ActorType.System,
            Action = AuditActions.SeedApplied,
            DetailsJson = JsonDefaults.Serialize(new
            {
                Profiles = seed.Profiles!.Count,
                Stations = seed.Stations!.Count,
                Settings = seed.Settings!.Count,
            }),
        });

        // Un solo SaveChanges: tutto o niente.
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return seed.Stations!.Count;
    }
}
