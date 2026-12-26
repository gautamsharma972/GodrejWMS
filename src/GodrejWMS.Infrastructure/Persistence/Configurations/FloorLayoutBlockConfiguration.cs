using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public sealed class FloorLayoutBlockConfiguration : IEntityTypeConfiguration<FloorLayoutBlock>
{
    public void Configure(EntityTypeBuilder<FloorLayoutBlock> builder)
    {
        builder.ToTable("FloorLayoutBlocks");
        builder.Property(x => x.Label).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Kind).HasConversion<int>();
        builder.Property(x => x.Section).HasConversion<int>();
        builder.Property(x => x.HoldsRackCodes).HasMaxLength(200);
        builder.HasIndex(x => new { x.WarehouseId, x.MapRow, x.MapOrder });
        builder.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(x => x.CreatedByUserId).HasMaxLength(450);
        builder.Property(x => x.UpdatedByUserId).HasMaxLength(450);
    }
}
