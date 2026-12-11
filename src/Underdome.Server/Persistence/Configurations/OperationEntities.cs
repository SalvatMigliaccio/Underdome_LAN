using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence.Configurations;

// Postazioni in esercizio: cambi di stato, richieste, comandi, avvisi (piano 009, par. 5.3).

// Req: CV-01, NF-06
internal sealed class StationStateEventConfiguration : IEntityTypeConfiguration<StationStateEvent>
{
    public void Configure(EntityTypeBuilder<StationStateEvent> builder)
    {
        builder.ToTable("StationStateEvents");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.HasIndex(e => new { e.StationId, e.OccurredAt });
        builder.HasOne<Station>().WithMany().HasForeignKey(e => e.StationId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Req: CV-03, PN-02 - una sola richiesta in attesa per postazione.
internal sealed class AccessRequestConfiguration : IEntityTypeConfiguration<AccessRequest>
{
    public void Configure(EntityTypeBuilder<AccessRequest> builder)
    {
        builder.ToTable("AccessRequests");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.HasIndex(r => r.StationId)
            .IsUnique()
            .HasFilter("\"Status\" = 'Pending'")
            .HasDatabaseName("IX_AccessRequests_StationId_Pending");
        builder.HasIndex(r => new { r.Status, r.ExpiresAt });
        builder.HasOne<Station>().WithMany().HasForeignKey(r => r.StationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Session>().WithMany().HasForeignKey(r => r.SessionId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Req: AG-03
internal sealed class CommandConfiguration : IEntityTypeConfiguration<Command>
{
    public void Configure(EntityTypeBuilder<Command> builder)
    {
        builder.ToTable("Commands");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.HasIndex(c => new { c.StationId, c.Status });
        builder.HasIndex(c => new { c.Status, c.ExpiresAt });
        builder.HasOne<Station>().WithMany().HasForeignKey(c => c.StationId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Req: PN-05
internal sealed class AlertConfiguration : IEntityTypeConfiguration<Alert>
{
    public void Configure(EntityTypeBuilder<Alert> builder)
    {
        builder.ToTable("Alerts");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.HasIndex(a => new { a.AcknowledgedAt, a.CreatedAt });
        builder.HasIndex(a => new { a.StationId, a.AgentAlertId })
            .IsUnique()
            .HasFilter("\"AgentAlertId\" IS NOT NULL")
            .HasDatabaseName("IX_Alerts_StationId_AgentAlertId");
        builder.HasOne<Station>().WithMany().HasForeignKey(a => a.StationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Session>().WithMany().HasForeignKey(a => a.SessionId).OnDelete(DeleteBehavior.Restrict);
    }
}
