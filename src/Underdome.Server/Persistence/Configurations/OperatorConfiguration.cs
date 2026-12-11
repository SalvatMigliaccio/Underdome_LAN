using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence.Configurations;

/// <summary>Configurazione EF Core per gli operatori del pannello (piano 016, par. 5.1).</summary>
// Req: PN-14, SC-14
internal sealed class OperatorConfiguration : IEntityTypeConfiguration<Operator>
{
    public void Configure(EntityTypeBuilder<Operator> builder)
    {
        builder.ToTable("Operators");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.Name).IsRequired().HasMaxLength(64).UseCollation("NOCASE");
        builder.Property(o => o.PinHash).IsRequired().HasMaxLength(256);
        builder.Property(o => o.Role).IsRequired();
        builder.Property(o => o.FailedAttempts).HasDefaultValue(0);
        builder.Property(o => o.SecurityStamp).IsRequired().HasMaxLength(64);

        builder.HasIndex(o => o.Name).IsUnique();
    }
}
