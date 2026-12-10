using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: NF-09, D-01, D-06 - dati iniziali da seed.json, applicati una sola volta (criteri 3 e 3 bis).
public sealed class SeedTests : IDisposable
{
    private readonly string _shared = Path.Combine(Path.GetTempPath(), "underdome-tests", "seed-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_shared))
        {
            Directory.Delete(_shared, recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "D-06")]
    [Trait("Req", "D-01")]
    public async Task FirstStartup_AppliesSeed()
    {
        await using var factory = new UnderdomeServerFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
        var ct = TestContext.Current.CancellationToken;

        var stations = await db.Stations.AsNoTracking().OrderBy(s => s.Number).ToListAsync(ct);
        var profiles = await db.StationProfiles.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var rates = await db.StationRates.AsNoTracking().ToDictionaryAsync(r => r.StationId, r => r.CentsPerHour, ct);

        Assert.Equal(Enumerable.Range(1, 11), stations.Select(s => s.Number));
        Assert.Equal(2, profiles.Count);
        Assert.Equal(11, rates.Count);
        foreach (var station in stations)
        {
            var simulator = station.Number == 11;
            Assert.Equal(simulator ? "Simulatore" : "Normale", profiles[station.ProfileId]);
            Assert.Equal(simulator ? 400 : 300, rates[station.Id]);
            Assert.Equal($"Postazione {station.Number}", station.DisplayName);
            Assert.Equal(StationState.Off, station.CurrentState);
            Assert.True(station.IsEnabled);
            Assert.Equal(0, station.StateVersion);
            Assert.Equal(0, station.LastAgentSequence);
        }

        var settings = await db.Settings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        Assert.Equal(
            new Dictionary<string, string>
            {
                [SettingKeys.BillingMinimumMinutes] = "30",
                [SettingKeys.AccessRequestTimeoutSeconds] = "300",
                [SettingKeys.PanelInactivityMinutes] = "15",
                [SettingKeys.AlertsSessionHourly] = "true",
                [SettingKeys.WakeTimeoutSeconds] = "180",
                [SettingKeys.CatalogVersion] = "0",
            },
            settings);

        var audit = Assert.Single(await db.AuditEntries.AsNoTracking().ToListAsync(ct));
        Assert.Equal(AuditActions.SeedApplied, audit.Action);
        Assert.Equal(ActorType.System, audit.ActorType);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "D-06")]
    public async Task SecondStartup_SameFolder_DoesNotReapplySeed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var first = SharedFactory())
        {
            _ = first.Services;
        }

        await using var second = SharedFactory();
        await using var scope = second.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();

        Assert.Equal(11, await db.Stations.CountAsync(ct));
        Assert.Equal(11, await db.StationRates.CountAsync(ct));
        Assert.Equal(2, await db.StationProfiles.CountAsync(ct));
        Assert.Equal(6, await db.Settings.CountAsync(ct));
        Assert.Equal(1, await db.AuditEntries.CountAsync(a => a.Action == AuditActions.SeedApplied, ct));

        // Nessuna migrazione in sospeso al secondo avvio: nessuna copia "pre-migration".
        var backups = Path.Combine(_shared, "backups");
        Assert.False(Directory.Exists(backups) && Directory.EnumerateFiles(backups).Any());
    }

    public static readonly TheoryData<string, string> InvalidSeeds = new()
    {
        { """{ "profiles": [ { "name": "Normale", "overlayCombo": "Select+Start" } ], "stations": [ { "number": 1, "displayName": "A", "profile": "Normale", "centsPerHour": 1 }, { "number": 1, "displayName": "B", "profile": "Normale", "centsPerHour": 1 } ], "settings": {} }""", "numero di postazione ripetuto: 1" },
        { """{ "profiles": [ { "name": "Normale", "overlayCombo": "Select+Start" } ], "stations": [ { "number": 1, "displayName": "A", "profile": "Fantasma", "centsPerHour": 1 } ], "settings": {} }""", "profilo inesistente 'Fantasma'" },
        { """{ "profiles": [ { "name": "Normale", "overlayCombo": "Select+Start" } ], "stations": [], "settings": {} }""", "nessuna postazione" },
        { """{ "profiles": [ { "name": "Normale", "overlayCombo": "Select+Start" } ], "stations": [ { "number": 1, "displayName": "A", "profile": "Normale", "centsPerHour": -1 } ], "settings": {} }""", "centsPerHour mancante o negativo" },
        { """{ "profiles": [ { "name": "Normale", "overlayCombo": "Select+Start" } ], "stations": [ { "number": 1, "displayName": "A", "profile": "Normale", "centsPerHour": 1 } ], "settings": {} }""", "impostazione mancante: 'Billing.MinimumMinutes'" },
        { "{ non json", "JSON non valido" },
    };

    [Theory]
    [MemberData(nameof(InvalidSeeds))]
    [Trait("Req", "NF-09")]
    public async Task Startup_InvalidSeed_IsRefusedWithMessage(string content, string expected)
    {
        Directory.CreateDirectory(_shared);
        var seedFile = Path.Combine(_shared, "bad-seed.json");
        await File.WriteAllTextAsync(seedFile, content, TestContext.Current.CancellationToken);
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Storage:SeedFile"] = seedFile,
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);

        // Req: D-30 - errore del database: Critical 1020 con la causa, poi 1004 di HostRunner; niente 1002.
        Assert.DoesNotContain(ex.Records, r => r.Id.Id == 1002);
        var record = Assert.Single(ex.Records, r => r.Id.Id == 1020);
        Assert.Equal(LogLevel.Critical, record.Level);
        Assert.Contains("seed.json non valido", record.Exception!.Message, StringComparison.Ordinal);
        Assert.Contains(expected, record.Exception.Message, StringComparison.Ordinal);
        Assert.Contains(ex.Records, r => r.Id.Id == 1004);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void VersionedSeed_IsValid_AndHasNoSecrets()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "seed.json");
        var text = File.ReadAllText(path);

        using var json = JsonDocument.Parse(text);
        Assert.Equal(11, json.RootElement.GetProperty("stations").GetArrayLength());
        foreach (var forbidden in new[] { "token", "password", "pin", "secret", "code" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private UnderdomeServerFactory SharedFactory()
        => new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?> { ["Storage:DataDirectory"] = _shared });
}
