using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence;

/// <summary>Contesto EF Core del database <c>underdome.db</c> (piano 009). Lo schema nasce solo dalle
/// migrazioni (mai <c>EnsureCreated</c>).</summary>
// Req: SV-02
public sealed class UnderdomeDbContext : DbContext
{
    public UnderdomeDbContext(DbContextOptions<UnderdomeDbContext> options)
        : base(options)
    {
    }

    public DbSet<Setting> Settings => Set<Setting>();

    public DbSet<StationProfile> StationProfiles => Set<StationProfile>();

    public DbSet<Station> Stations => Set<Station>();

    public DbSet<StationRate> StationRates => Set<StationRate>();

    public DbSet<WakeSchedule> WakeSchedules => Set<WakeSchedule>();

    public DbSet<StationStateEvent> StationStateEvents => Set<StationStateEvent>();

    public DbSet<AccessRequest> AccessRequests => Set<AccessRequest>();

    public DbSet<Command> Commands => Set<Command>();

    public DbSet<Alert> Alerts => Set<Alert>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<SessionEvent> SessionEvents => Set<SessionEvent>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<Operator> Operators => Set<Operator>();

    public DbSet<PanelSession> PanelSessions => Set<PanelSession>();

    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();

    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();

    public DbSet<CatalogAssignment> CatalogAssignments => Set<CatalogAssignment>();

    public DbSet<StationInstalledItem> StationInstalledItems => Set<StationInstalledItem>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        // Req: TR-04 - orari come tick UTC (long): confronti e ordinamenti corretti in SQL.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();

        // Ora locale delle sveglie come testo HH:mm.
        configurationBuilder.Properties<TimeOnly>().HaveConversion<HourMinuteConverter>();

        // Enum come testo: leggibili nel file e stabili se si aggiungono valori.
        configurationBuilder.Properties<Enum>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(UnderdomeDbContext).Assembly);
    }

    /// <summary><see cref="DateTimeOffset"/> salvato come tick UTC; un offset diverso da 0 si converte in UTC.</summary>
    internal sealed class UtcTicksConverter : ValueConverter<DateTimeOffset, long>
    {
        public UtcTicksConverter()
            : base(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero))
        {
        }
    }

    /// <summary><see cref="TimeOnly"/> salvato come testo <c>HH:mm</c>.</summary>
    internal sealed class HourMinuteConverter : ValueConverter<TimeOnly, string>
    {
        public HourMinuteConverter()
            : base(
                v => v.ToString("HH:mm", CultureInfo.InvariantCulture),
                v => TimeOnly.ParseExact(v, "HH:mm", CultureInfo.InvariantCulture))
        {
        }
    }
}
