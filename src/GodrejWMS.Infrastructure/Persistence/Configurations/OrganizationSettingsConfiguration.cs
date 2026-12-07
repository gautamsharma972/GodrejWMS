using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public class OrganizationSettingsConfiguration : IEntityTypeConfiguration<OrganizationSettings>
{
    public void Configure(EntityTypeBuilder<OrganizationSettings> builder)
    {
        builder.ToTable("OrganizationSettings");
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.ProductivityAnalysisEnabled).HasDefaultValue(false);
        builder.Property(s => s.AiChatEnabled).HasDefaultValue(false);
        builder.Property(s => s.AiImportsEnabled).HasDefaultValue(false);
        builder.Property(s => s.AiRoleHourlyLimits).HasMaxLength(1000).HasDefaultValue(string.Empty);
        builder.Property(s => s.AiDisabledOperations).HasMaxLength(200).HasDefaultValue(string.Empty);
        builder.Property(s => s.AiMonthlyBudgetUsd).HasPrecision(12, 2);
        builder.Property(s => s.AiBudgetAlertPercent).HasDefaultValue(80);

    }
}
