using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence.Configurations;

// Configurazione: impostazioni, profili, postazioni, tariffe, sveglie (piano 009, par. 5.3).

// Req: NF-09
internal sealed class SettingConfiguration : IEntityTypeConfiguration<Setting>
{
    public void Configure(EntityTypeBuilder<Setting> builder)
    {
        builder.ToTable("Settings");
        builder.HasKey(s => s.Key);
    }
}

// Req: PN-13
internal sealed class StationProfileConfiguration : IEntityTypeConfiguration<StationProfile>
{
    public void Configure(EntityTypeBuilder<StationProfile> builder)
    {
        builder.ToTable("StationProfiles");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.HasIndex(p => p.Name).IsUnique();
    }
}

// Req: D-01, SC-13, TR-04
internal sealed class StationConfiguration : IEntityTypeConfiguration<Station>
{
    public void Configure(EntityTypeBuilder<Station> builder)
    {
        builder.ToTable("Stations");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.LastAgentSequence).HasDefaultValue(0L);
        builder.Property(s => s.EnrollmentEpoch).HasDefaultValue(0);
        builder.Property(s => s.PendingShutdownAfterCleanup).HasDefaultValue(false);
        builder.Property(s => s.StateVersion).IsConcurrencyToken();

        builder.HasIndex(s => s.Number).IsUnique();
        builder.HasIndex(s => s.AgentTokenHash).IsUnique().HasFilter("\"AgentTokenHash\" IS NOT NULL");
        builder.HasIndex(s => s.EnrollmentCodeHash).IsUnique().HasFilter("\"EnrollmentCodeHash\" IS NOT NULL");

        builder.HasOne<StationProfile>().WithMany().HasForeignKey(s => s.ProfileId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Req: TR-01
internal sealed class StationRateConfiguration : IEntityTypeConfiguration<StationRate>
{
    public void Configure(EntityTypeBuilder<StationRate> builder)
    {
        builder.ToTable("StationRates");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.HasIndex(r => new { r.StationId, r.EffectiveFrom }).IsUnique();
        builder.HasOne<Station>().WithMany().HasForeignKey(r => r.StationId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Req: WL-02
internal sealed class WakeScheduleConfiguration : IEntityTypeConfiguration<WakeSchedule>
{
    public void Configure(EntityTypeBuilder<WakeSchedule> builder)
    {
        builder.ToTable("WakeSchedules");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).ValueGeneratedNever();
    }
}
