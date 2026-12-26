using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public sealed class WarehouseEquipmentConfiguration : IEntityTypeConfiguration<WarehouseEquipment>
{
    public void Configure(EntityTypeBuilder<WarehouseEquipment> builder)
    {
        builder.ToTable("WarehouseEquipment");
        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Model).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.WarehouseId, x.SortOrder });
        builder.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(x => x.CreatedByUserId).HasMaxLength(450);
        builder.Property(x => x.UpdatedByUserId).HasMaxLength(450);
    }
}
