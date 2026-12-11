using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Underdome.Contracts.Agents;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: SV-02, NF-04, TR-04, PN-05, SC-13
// Verifica QA indipendente dell'aggiornamento da un DB gia' alla prima migrazione (20261210103250_InitialCreate)
// verso la seconda migrazione (20261211093544_AddEnrollmentEpochAndAlertId) con backup pre-migrazione VACUUM INTO.
public sealed class QaMigrationUpgradeTests
{
    private const string InitialMigrationId = "20261210103250_InitialCreate";
    private const string SecondMigrationId = "20261211093544_AddEnrollmentEpochAndAlertId";
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);
    private static readonly Actor Operator = Actor.Operator(Guid.Parse("33333333-3333-7333-8333-333333333333"));

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "NF-04")]
    [Trait("Req", "TR-04")]
    [Trait("Req", "PN-05")]
    [Trait("Req", "SC-13")]
    public async Task UpgradeFromInitialCreateToAddEnrollmentEpochAndAlertId_CreatesVacuumBackupPreservesDataAndEnforcesNewIndexes()
    {
        var ct = TestContext.Current.CancellationToken;
        using var dataDir = new TempDirectory("qa-mig-upgrade");
        try
        {
            var dbFile = Path.Combine(dataDir.Path, "db", "underdome.db");
            var backupDir = Path.Combine(dataDir.Path, "backups");
            Directory.CreateDirectory(Path.GetDirectoryName(dbFile)!);

            var profileId = Guid.CreateVersion7(T0);
            var stationId = Guid.CreateVersion7(T0.AddSeconds(1));
            var rateId = Guid.CreateVersion7(T0.AddSeconds(2));
            var oldSessionId = Guid.CreateVersion7(T0.AddSeconds(3));
            var oldEventId = Guid.CreateVersion7(T0.AddSeconds(4));
            var oldAlertId = Guid.CreateVersion7(T0.AddSeconds(5));

            // 1. Crea il database applicando SOLO la prima migrazione (20261210103250_InitialCreate).
            var connStr = DatabaseLocation.BuildConnectionString(dbFile);
            var optionsBuilder = new DbContextOptionsBuilder<UnderdomeDbContext>();
            UnderdomeDbContextOptions.Configure(optionsBuilder, connStr);
            await using (var initialDb = new UnderdomeDbContext(optionsBuilder.Options))
            {
                var migrator = initialDb.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(InitialMigrationId, ct);
            }

            SqliteConnection.ClearAllPools();

            // Popola dati realistici nello schema della prima migrazione (senza EnrollmentEpoch ne' AgentAlertId).
            var ticks = T0.UtcTicks;
            var pId = profileId.ToString("D").ToUpperInvariant();
            var stId = stationId.ToString("D").ToUpperInvariant();
            var rId = rateId.ToString("D").ToUpperInvariant();
            var sessId = oldSessionId.ToString("D").ToUpperInvariant();
            var evId = oldEventId.ToString("D").ToUpperInvariant();
            var alId = oldAlertId.ToString("D").ToUpperInvariant();

            await SqliteTestHelpers.ExecuteAsync(
                dbFile,
                $$"""
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('Billing.MinimumMinutes', '30', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('AccessRequest.TimeoutSeconds', '300', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('Panel.InactivityMinutes', '15', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('Alerts.SessionHourly', 'true', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('Wake.TimeoutSeconds', '180', {{ticks}});
                INSERT INTO Settings (Key, Value, UpdatedAt) VALUES ('CatalogVersion', '0', {{ticks}});

                INSERT INTO StationProfiles (Id, Name, OverlayCombo, ExcludedInputDevicesJson)
                VALUES ('{{pId}}', 'Normale', 'Select+Start', '[]');

                INSERT INTO Stations (Id, Number, DisplayName, ProfileId, LastAgentSequence, IsEnabled, CurrentState, StateVersion)
                VALUES ('{{stId}}', 1, 'Postazione 1', '{{pId}}', 1, 1, 'Off', 0);

                INSERT INTO StationRates (Id, StationId, CentsPerHour, EffectiveFrom)
                VALUES ('{{rId}}', '{{stId}}', 300, {{ticks}});

                INSERT INTO Sessions (Id, StationId, OpenedAt, OpenedVia, RateCentsPerHourSnapshot, MinimumMinutesSnapshot, Status, ClosedAt, AmountCents, PaymentStatus)
                VALUES ('{{sessId}}', '{{stId}}', {{ticks}}, 'Panel', 300, 30, 'Closed', {{ticks}}, 150, 'Paid');

                INSERT INTO SessionEvents (Id, SessionId, StationId, Type, OccurredAt, Source, AgentSequence, RecordedAt)
                VALUES ('{{evId}}', '{{sessId}}', '{{stId}}', 'FirstGameStarted', {{ticks}}, 'Agent', 1, {{ticks}});

                INSERT INTO Alerts (Id, Type, StationId, CreatedAt, DetailsJson)
                VALUES ('{{alId}}', 'StaffCall', '{{stId}}', {{ticks}}, '{"legacy":true}');
                """);

            // 2. Avvia l'host su quel database: deve creare il backup VACUUM INTO e applicare la seconda migrazione.
            var time = new TimerTimeProvider(T0.AddHours(1));
            await using (var factory = SessionTestHelpers.CreateHost(time, new Dictionary<string, string?>
            {
                ["Storage:DataDirectory"] = dataDir.Path,
            }))
            {
                _ = factory.Services;

                // 3. Verifica DB aggiornato via EF Core: nessun cambio pendente, dati preservati.
                await factory.WithDbAsync(async db =>
                {
                    Assert.False(db.Database.HasPendingModelChanges());
                    Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));

                    var migratedStation = await db.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, ct);
                    Assert.Equal(0, migratedStation.EnrollmentEpoch);
                    Assert.Equal(1L, migratedStation.LastAgentSequence);

                    var migratedEvent = await db.SessionEvents.AsNoTracking().SingleAsync(e => e.Id == oldEventId, ct);
                    Assert.Equal(0, migratedEvent.EnrollmentEpoch);
                    Assert.Equal(1L, migratedEvent.AgentSequence);

                    var migratedAlert = await db.Alerts.AsNoTracking().SingleAsync(a => a.Id == oldAlertId, ct);
                    Assert.Null(migratedAlert.AgentAlertId);
                    return 0;
                });

                // 4. Re-enrollment sulla postazione migrata: EnrollmentEpoch passa da 0 a 1 e seq=1 non collide con la riga legacy (epoch 0, seq 1).
                var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
                Assert.Equal(stationId, enrolled.StationId);
                await SessionTestHelpers.BringStationToReadyAsync(factory, stationId, ct);

                var now = time.GetUtcNow();
                var newAlertId = Guid.CreateVersion7(now);
                await using (var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token))
                {
                    var hello = await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
                    Assert.Equal(0L, hello.ServerLastSequence);

                    var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
                    Assert.True(open.IsOk);
                    var newSessionId = open.SessionId!.Value;

                    var ack = await agent.ReportEventsAsync(
                        new AgentEvent(Guid.CreateVersion7(now), 1, AgentEventType.FirstGameStarted, now, SessionTestHelpers.Game(newSessionId)));
                    Assert.Equal(1L, ack.LastSequence);
                    Assert.Empty(ack.Rejected);

                    // 5. ReportAlert duplicato sul DB aggiornato usa IX_Alerts_StationId_AgentAlertId senza interferire con gli avvisi legacy (AgentAlertId NULL).
                    var alertMsg = new AgentAlert(newAlertId, AgentAlertType.StaffCall, now, "help", "Dopo upgrade");
                    await agent.ReportAlertAsync(alertMsg);
                    await agent.ReportAlertAsync(alertMsg);
                }

                var newAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
                    .Where(a => a.StationId == stationId && a.AgentAlertId == newAlertId)
                    .ToListAsync(ct));
                Assert.Single(newAlerts);
            }

            SqliteConnection.ClearAllPools();

            // 6. Verifica backup pre-migrazione VACUUM INTO e schema/indici SQLite a host fermo.
            var backupFile = Assert.Single(Directory.GetFiles(backupDir, "pre-migration-*.db"));
            Assert.StartsWith($"pre-migration-{InitialMigrationId}-", Path.GetFileName(backupFile), StringComparison.Ordinal);
            Assert.Equal(["ok"], await SqliteTestHelpers.ScalarListAsync(backupFile, "PRAGMA integrity_check"));
            Assert.Equal([InitialMigrationId], await SqliteTestHelpers.ScalarListAsync(backupFile, "SELECT MigrationId FROM __EFMigrationsHistory"));
            Assert.Equal([evId], await SqliteTestHelpers.ScalarListAsync(backupFile, "SELECT Id FROM SessionEvents"));
            Assert.Equal([alId], await SqliteTestHelpers.ScalarListAsync(backupFile, "SELECT Id FROM Alerts"));
            var backupStationCols = await SqliteTestHelpers.ScalarListAsync(backupFile, "SELECT name FROM pragma_table_info('Stations')");
            Assert.DoesNotContain("EnrollmentEpoch", backupStationCols);

            var applied = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId");
            Assert.Contains(InitialMigrationId, applied);
            Assert.Contains(SecondMigrationId, applied);
            Assert.True(applied.Count >= 2);
            var seqIndexCols = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT name FROM pragma_index_info('IX_SessionEvents_StationId_AgentSequence') ORDER BY seqno");
            Assert.Equal(["StationId", "EnrollmentEpoch", "AgentSequence"], seqIndexCols);
            var alertIndexCols = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT name FROM pragma_index_info('IX_Alerts_StationId_AgentAlertId') ORDER BY seqno");
            Assert.Equal(["StationId", "AgentAlertId"], alertIndexCols);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }
}
