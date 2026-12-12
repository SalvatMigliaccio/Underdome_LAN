using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Underdome.Server.Persistence.Entities;

namespace Underdome.Server.Persistence.Configurations;

// Configurazione EF Core per catalogo, assegnazioni, stato installato e media (piano 019, par. 5.2).

// Req: PN-10, FE-11
internal sealed class MediaFileConfiguration : IEntityTypeConfiguration<MediaFile>
{
    public void Configure(EntityTypeBuilder<MediaFile> builder)
    {
        builder.ToTable("MediaFiles");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Sha256).IsRequired().HasMaxLength(64);
        builder.Property(m => m.ContentType).IsRequired().HasMaxLength(32);
        builder.Property(m => m.RelativePath).IsRequired().HasMaxLength(80);
        builder.HasIndex(m => m.Sha256).IsUnique();
    }
}

// Req: PN-10, FE-09, AG-07, AG-09, NF-09
internal sealed class CatalogItemConfiguration : IEntityTypeConfiguration<CatalogItem>
{
    public void Configure(EntityTypeBuilder<CatalogItem> builder)
    {
        builder.ToTable("CatalogItems");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Name).IsRequired().HasMaxLength(100);
        builder.Property(c => c.Kind).IsRequired();
        builder.Property(c => c.Launcher).IsRequired();
        builder.Property(c => c.LaunchCommand).IsRequired().HasMaxLength(512);
        builder.Property(c => c.LaunchArguments).HasMaxLength(512);
        builder.Property(c => c.ExecutableMatchersJson).IsRequired();
        builder.Property(c => c.Description).IsRequired().HasMaxLength(200);
        builder.Property(c => c.Row).IsRequired().HasMaxLength(32);
        builder.Property(c => c.IsEnabled).HasDefaultValue(true);
        builder.Property(c => c.Version).HasDefaultValue(1L);

        builder.HasIndex(c => new { c.IsEnabled, c.SortOrder });
        builder.HasOne<MediaFile>().WithMany().HasForeignKey(c => c.CoverMediaId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MediaFile>().WithMany().HasForeignKey(c => c.LogoMediaId).OnDelete(DeleteBehavior.Restrict);
    }
}

// Req: PN-10, FE-09
internal sealed class CatalogAssignmentConfiguration : IEntityTypeConfiguration<CatalogAssignment>
{
    public void Configure(EntityTypeBuilder<CatalogAssignment> builder)
    {
        builder.ToTable("CatalogAssignments");
        builder.HasKey(a => new { a.CatalogItemId, a.StationId });
        builder.HasIndex(a => a.StationId);
        builder.HasOne<CatalogItem>().WithMany().HasForeignKey(a => a.CatalogItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Station>().WithMany().HasForeignKey(a => a.StationId).OnDelete(DeleteBehavior.Cascade);
    }
}

// Req: FE-10
internal sealed class StationInstalledItemConfiguration : IEntityTypeConfiguration<StationInstalledItem>
{
    public void Configure(EntityTypeBuilder<StationInstalledItem> builder)
    {
        builder.ToTable("StationInstalledItems");
        builder.HasKey(i => new { i.StationId, i.CatalogItemId });
        builder.HasIndex(i => i.CatalogItemId);
        builder.HasOne<Station>().WithMany().HasForeignKey(i => i.StationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CatalogItem>().WithMany().HasForeignKey(i => i.CatalogItemId).OnDelete(DeleteBehavior.Cascade);
    }
}
