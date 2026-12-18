using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SV-02, PN-14 - migrazione AddOperators su DB vuoto ed esistente M2, unicita' case-insensitive di Name (criterio 1).
public sealed class OperatorPersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "PN-14")]
    public async Task Migration_OnEmptyDatabase_CreatesOperatorsTableWithCaseInsensitiveUniqueName()
    {
        await using var database = await TestDatabase.CreateAsync(Ct);

        await using (var ctx = database.CreateContext())
        {
            ctx.Operators.Add(NewOperator("Max"));
            await ctx.SaveChangesAsync(Ct);
        }

        await using (var ctx = database.CreateContext())
        {
            ctx.Operators.Add(NewOperator("max"));
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync(Ct));
            Assert.NotNull(ex.InnerException);
        }

        await using (var ctx = database.CreateContext())
        {
            var saved = await ctx.Operators.AsNoTracking().ToListAsync(Ct);
            var only = Assert.Single(saved);
            Assert.Equal("Max", only.Name);
        }
    }

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "PN-14")]
    public async Task Migration_FromM2Schema_AppliesAddOperatorsWithoutDataLoss()
    {
        using var dir = new TempDirectory("op-mig");
        var dbFile = dir.Combine("underdome.db");
        var options = new DbContextOptionsBuilder<UnderdomeDbContext>()
            .UseSqlite(DatabaseLocation.BuildConnectionString(dbFile))
            .Options;

        // 1. Applica solo le migrazioni fino a M2 (esclusa AddOperators).
        await using (var ctx = new UnderdomeDbContext(options))
        {
            var migrator = ctx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261211093544_AddEnrollmentEpochAndAlertId", Ct);
            ctx.Settings.Add(new Setting { Key = "Test.BeforeM3", Value = "ok", UpdatedAt = TestData.T0 });
            await ctx.SaveChangesAsync(Ct);
        }

        // 2. Applica l'upgrade completo (include AddOperators).
        await using (var ctx = new UnderdomeDbContext(options))
        {
            await ctx.Database.MigrateAsync(Ct);
            var preserved = await ctx.Settings.AsNoTracking().SingleAsync(s => s.Key == "Test.BeforeM3", Ct);
            Assert.Equal("ok", preserved.Value);

            ctx.Operators.Add(NewOperator("AdminM3"));
            await ctx.SaveChangesAsync(Ct);
        }

        try
        {
            var migrations = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT MigrationId FROM __EFMigrationsHistory");
            Assert.Equal(7, migrations.Count); // piano 056: + AddCommandDeliveredAt
            Assert.Contains(migrations, m => m.EndsWith("_AddOperators", StringComparison.Ordinal));
            Assert.Contains(migrations, m => m.EndsWith("_AddStationPendingShutdown", StringComparison.Ordinal));
            Assert.Contains(migrations, m => m.EndsWith("_AddCatalogAndMedia", StringComparison.Ordinal));
            Assert.Contains(migrations, m => m.EndsWith("_AddCommandDeliveredAt", StringComparison.Ordinal));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static Operator NewOperator(string name) => new()
    {
        Id = Guid.CreateVersion7(TestData.T0),
        Name = name,
        PinHash = "v1$600000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
        Role = OperatorRole.Admin,
        IsEnabled = true,
        FailedAttempts = 0,
        SecurityStamp = "stamp-test-123456",
        CreatedAt = TestData.T0,
        UpdatedAt = TestData.T0,
    };
}
