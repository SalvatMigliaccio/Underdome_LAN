using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence.Configurations;

// Sessioni, eventi di sessione e registro (piano 009, par. 5.3).

// Req: TR-02, PN-06 - una sola sessione aperta per postazione.
internal sealed class SessionConfiguration : IEntityTypeConfiguration<Session>
{
    public void Configure(EntityTypeBuilder<Session> builder)
    {
        builder.ToTable("Sessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.HasIndex(s => s.StationId)
            .IsUnique()
            .HasFilter("\"Status\" = 'Open'")
            .HasDatabaseName("IX_Sessions_StationId_Open");
        builder.HasOne<Station>().WithMany().HasForeignKey(s => s.StationId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Req: TR-04, NF-04, SC-13 - Id generato da chi crea l'evento; (StationId, EnrollmentEpoch, AgentSequence) unico.
internal sealed class SessionEventConfiguration : IEntityTypeConfiguration<SessionEvent>
{
    public void Configure(EntityTypeBuilder<SessionEvent> builder)
    {
        builder.ToTable("SessionEvents");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.EnrollmentEpoch).HasDefaultValue(0);
        builder.HasIndex(e => new { e.StationId, e.EnrollmentEpoch, e.AgentSequence })
            .IsUnique()
            .HasFilter("\"AgentSequence\" IS NOT NULL")
            .HasDatabaseName("IX_SessionEvents_StationId_AgentSequence");
        builder.HasIndex(e => new { e.SessionId, e.OccurredAt });
        builder.HasOne<Session>().WithMany().HasForeignKey(e => e.SessionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Station>().WithMany().HasForeignKey(e => e.StationId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Req: NF-06
internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("AuditEntries");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.HasIndex(a => a.OccurredAt);
    }
}
