using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public sealed class BrandPickerAssignmentConfiguration : IEntityTypeConfiguration<BrandPickerAssignment>
{
    public void Configure(EntityTypeBuilder<BrandPickerAssignment> builder)
    {
        builder.ToTable("BrandPickerAssignments");
        builder.HasKey(a => new { a.UserId, a.BrandId });
        builder.Property(a => a.UserId).HasMaxLength(450);
        builder.Property(a => a.AssignedByUserName).HasMaxLength(256);
        builder.HasOne(a => a.Brand).WithMany().HasForeignKey(a => a.BrandId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => a.BrandId);
    }
}
