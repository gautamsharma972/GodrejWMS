using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public sealed class StoragePalletSizeConfiguration : IEntityTypeConfiguration<StoragePalletSize>
{
    public void Configure(EntityTypeBuilder<StoragePalletSize> builder)
    {
        builder.ToTable("StoragePalletSizes", t =>
            t.HasCheckConstraint("CK_StoragePalletSizes_Owner",
                "(`AopDescriptionId` IS NULL AND `MaterialId` IS NOT NULL) OR (`AopDescriptionId` IS NOT NULL AND `MaterialId` IS NULL)"));

        // One size per owner and type. MySQL lets several NULLs share a unique index, so each index only constrains its own owner.
        builder.HasIndex(x => new { x.AopDescriptionId, x.LocationTypeId }).IsUnique();
        builder.HasIndex(x => new { x.MaterialId, x.LocationTypeId }).IsUnique();

        builder.HasOne(x => x.AopDescription).WithMany().HasForeignKey(x => x.AopDescriptionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Material).WithMany().HasForeignKey(x => x.MaterialId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.LocationType).WithMany().HasForeignKey(x => x.LocationTypeId).OnDelete(DeleteBehavior.Restrict);

        builder.Property(x => x.CreatedByUserId).HasMaxLength(450);
        builder.Property(x => x.UpdatedByUserId).HasMaxLength(450);
    }
}
