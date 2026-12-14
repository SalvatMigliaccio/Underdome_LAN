using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence.Configurations;

/// <summary>Configurazione EF Core delle sessioni del pannello (piano 029, par. 5.1).</summary>
// Req: SC-14, PN-14
internal sealed class PanelSessionConfiguration : IEntityTypeConfiguration<PanelSession>
{
    public void Configure(EntityTypeBuilder<PanelSession> builder)
    {
        builder.ToTable("PanelSessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.HasIndex(s => s.OperatorId);
        builder.HasIndex(s => s.LastSeenAt);
        builder.HasOne<Operator>().WithMany().HasForeignKey(s => s.OperatorId).OnDelete(DeleteBehavior.Cascade);
    }
}
