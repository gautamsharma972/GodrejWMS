using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public class PulloutTransactionConfiguration : IEntityTypeConfiguration<PulloutTransaction>
{
    public void Configure(EntityTypeBuilder<PulloutTransaction> builder)
    {
        builder.ToTable("PulloutTransactions");
        builder.Property(t => t.RowVersion).IsConcurrencyToken();

        builder.HasIndex(t => t.ReferenceNumber).IsUnique();
        builder.HasIndex(t => new { t.WarehouseId, t.CreatedAt });
        builder.HasIndex(t => t.ClientIndentNumber);
        builder.HasIndex(t => new { t.WarehouseId, t.UploadHash });
        builder.Property(t => t.UploadHash).HasMaxLength(64);
        builder.Property(t => t.Status).HasConversion<int>();
        builder.HasIndex(t => new { t.Status, t.WarehouseId });
        builder.Property(t => t.UploadFingerprint).HasMaxLength(64);
        builder.HasIndex(t => new { t.WarehouseId, t.UploadFingerprint });
        builder.Property(t => t.InitiatedByUserId).HasMaxLength(450);
        builder.Property(t => t.InitiatedByUserName).HasMaxLength(256);
        builder.HasOne(t => t.Warehouse).WithMany().HasForeignKey(t => t.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(t => t.ReferenceNumber).HasMaxLength(40).IsRequired();
        builder.Property(t => t.ClientIndentNumber).HasMaxLength(100);
        builder.Property(t => t.RejectedByUserId).HasMaxLength(450);
        builder.Property(t => t.RejectedByUserName).HasMaxLength(256);
        builder.Property(t => t.RejectionReason).HasMaxLength(500);
        builder.Property(t => t.CreatedByUserId).HasMaxLength(450);
        builder.Property(t => t.UpdatedByUserId).HasMaxLength(450);
        builder.Property(t => t.TransportName).HasMaxLength(200);
        builder.Property(t => t.VehicleNumber).HasMaxLength(50);
        builder.Property(t => t.GateNumber).HasMaxLength(50);
        builder.Property(t => t.DriverNumber).HasMaxLength(100);
        builder.Property(t => t.PlanTime).HasMaxLength(50);
        builder.Property(t => t.DateText).HasMaxLength(50);
        builder.Property(t => t.StartTime).HasMaxLength(50);
        builder.Property(t => t.EndTime).HasMaxLength(50);
        builder.Property(t => t.WeightText).HasMaxLength(100);
        builder.Property(t => t.VolumeText).HasMaxLength(100);

        builder.HasMany(t => t.Lines)
            .WithOne(l => l.PulloutTransaction)
            .HasForeignKey(l => l.PulloutTransactionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class PulloutTransactionLineConfiguration : IEntityTypeConfiguration<PulloutTransactionLine>
{
    public void Configure(EntityTypeBuilder<PulloutTransactionLine> builder)
    {
        builder.ToTable("PulloutTransactionLines");

        builder.Property(l => l.RequestedQuantityBoxes).HasPrecision(14, 3);
        builder.Property(l => l.PickedQuantityBoxes).HasPrecision(14, 3);
        builder.Property(l => l.Remarks).HasMaxLength(500);
        builder.Property(l => l.Priority).HasMaxLength(50);

        builder.HasOne(l => l.Material)
            .WithMany()
            .HasForeignKey(l => l.MaterialId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(l => l.Picks)
            .WithOne(p => p.PulloutTransactionLine)
            .HasForeignKey(p => p.PulloutTransactionLineId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class PulloutPickConfiguration : IEntityTypeConfiguration<PulloutPick>
{
    public void Configure(EntityTypeBuilder<PulloutPick> builder)
    {
        builder.ToTable("PulloutPicks");

        builder.Property(p => p.QuantityBoxes).HasPrecision(14, 3);
        builder.Property(p => p.OverrideReason).HasMaxLength(250);
        builder.Property(p => p.PickedQuantityBoxes).HasPrecision(14, 3);
        builder.Property(p => p.PickedByUserId).HasMaxLength(450);
        builder.Property(p => p.PickedByUserName).HasMaxLength(256);
        builder.Property(p => p.MoveQuantityBoxes).HasPrecision(14, 3);
        builder.Property(p => p.MoveOverrideReason).HasMaxLength(250);
        builder.HasOne(p => p.MoveToPalletPosition)
            .WithMany()
            .HasForeignKey(p => p.MoveToPalletPositionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.PalletPosition)
            .WithMany()
            .HasForeignKey(p => p.PalletPositionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
