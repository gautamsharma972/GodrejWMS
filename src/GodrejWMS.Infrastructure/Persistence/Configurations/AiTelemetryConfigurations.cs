using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public sealed class AiUsageLogConfiguration : IEntityTypeConfiguration<AiUsageLog>
{
    public void Configure(EntityTypeBuilder<AiUsageLog> builder)
    {
        builder.ToTable("AiUsageLogs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UserId).HasMaxLength(450);
        builder.Property(x => x.UserName).HasMaxLength(256);
        builder.Property(x => x.Feature).HasMaxLength(40).IsRequired();
        builder.Property(x => x.Model).HasMaxLength(100).IsRequired();
        builder.Property(x => x.CostUsd).HasPrecision(18, 6);
        builder.Property(x => x.Error).HasMaxLength(500);
        builder.HasIndex(x => x.OccurredAt);
        builder.HasIndex(x => new { x.UserId, x.OccurredAt });
    }
}

public sealed class AiActionLogConfiguration : IEntityTypeConfiguration<AiActionLog>
{
    public void Configure(EntityTypeBuilder<AiActionLog> builder)
    {
        builder.ToTable("AiActionLogs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UserId).HasMaxLength(450);
        builder.Property(x => x.UserName).HasMaxLength(256);
        builder.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Action).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Summary).HasMaxLength(4000).IsRequired();
        builder.Property(x => x.Outcome).HasMaxLength(20).IsRequired();
        builder.Property(x => x.Error).HasMaxLength(1000);
        builder.HasIndex(x => x.OccurredAt);
    }
}

public sealed class AiScheduledReportConfiguration : IEntityTypeConfiguration<AiScheduledReport>
{
    public void Configure(EntityTypeBuilder<AiScheduledReport> builder)
    {
        builder.ToTable("AiScheduledReports");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UserId).HasMaxLength(450).IsRequired();
        builder.Property(x => x.UserName).HasMaxLength(256);
        builder.Property(x => x.Title).HasMaxLength(120).IsRequired();
        builder.Property(x => x.Target).HasMaxLength(80).IsRequired();
        builder.Property(x => x.Search).HasMaxLength(200);
        builder.HasIndex(x => new { x.IsActive, x.NextRunAt });
        builder.HasIndex(x => x.UserId);
    }
}

public sealed class AiScheduledRunConfiguration : IEntityTypeConfiguration<AiScheduledRun>
{
    public void Configure(EntityTypeBuilder<AiScheduledRun> builder)
    {
        builder.ToTable("AiScheduledRuns");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UserId).HasMaxLength(450).IsRequired();
        builder.Property(x => x.Error).HasMaxLength(1000);
        builder.Property(x => x.ResultJson).HasColumnType("longtext");
        builder.HasIndex(x => new { x.AiScheduledReportId, x.RanAt });
        builder.HasIndex(x => new { x.UserId, x.RanAt });
    }
}
