using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public sealed class ProductivitySettingsConfiguration : IEntityTypeConfiguration<ProductivitySettings>
{
    public void Configure(EntityTypeBuilder<ProductivitySettings> builder)
    {
        builder.ToTable("ProductivitySettings");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.TimeZoneId).HasMaxLength(100).IsRequired();
        builder.Property(s => s.UpdatedByUserName).HasMaxLength(256);
    }
}
