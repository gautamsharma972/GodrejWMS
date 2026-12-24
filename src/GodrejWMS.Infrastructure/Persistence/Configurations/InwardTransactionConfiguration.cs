using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodrejWMS.Infrastructure.Persistence.Configurations;

public class InwardTransactionConfiguration : IEntityTypeConfiguration<InwardTransaction>
{
    public void Configure(EntityTypeBuilder<InwardTransaction> builder)
    {
        builder.ToTable("InwardTransactions");

        builder.HasIndex(t => t.ReferenceNumber).IsUnique();
        builder.HasIndex(t => new { t.WarehouseId, t.CreatedAt });
        builder.HasIndex(t => new { t.WarehouseId, t.UploadHash });
        builder.Property(t => t.UploadHash).HasMaxLength(64);
        builder.Property(t => t.Status).HasConversion<int>();
        builder.HasIndex(t => new { t.Status, t.WarehouseId });
        builder.Property(t => t.UploadFingerprint).HasMaxLength(64);
        builder.Property(t => t.RowVersion).IsConcurrencyToken();
        builder.HasIndex(t => new { t.WarehouseId, t.UploadFingerprint });
        builder.Property(t => t.InitiatedByUserId).HasMaxLength(450);
        builder.Property(t => t.InitiatedByUserName).HasMaxLength(256);
        builder.HasOne(t => t.Warehouse).WithMany().HasForeignKey(t => t.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(t => t.ReferenceNumber).HasMaxLength(40).IsRequired();
        builder.Property(t => t.CreatedByUserId).HasMaxLength(450);
        builder.Property(t => t.UpdatedByUserId).HasMaxLength(450);
        builder.Property(t => t.RejectedByUserId).HasMaxLength(450);
        builder.Property(t => t.RejectedByUserName).HasMaxLength(256);
        builder.Property(t => t.RejectionReason).HasMaxLength(500);
        builder.Property(t => t.VehicleNumber).HasMaxLength(50);
        builder.Property(t => t.LrNumber).HasMaxLength(50);
        builder.Property(t => t.ReceivedFrom).HasMaxLength(200);

        builder.HasMany(t => t.Lines)
            .WithOne(l => l.InwardTransaction)
            .HasForeignKey(l => l.InwardTransactionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(t => t.UnsavedLines)
            .WithOne(l => l.InwardTransaction)
            .HasForeignKey(l => l.InwardTransactionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class InwardUnsavedLineConfiguration : IEntityTypeConfiguration<InwardUnsavedLine>
{
    public void Configure(EntityTypeBuilder<InwardUnsavedLine> builder)
    {
        builder.ToTable("InwardUnsavedLines");

        builder.Property(l => l.CodeText).HasMaxLength(100).IsRequired();
        builder.Property(l => l.Description).HasMaxLength(300);
        builder.Property(l => l.QuantityBoxes).HasPrecision(14, 3);
        builder.Property(l => l.Reason).HasMaxLength(300).IsRequired();
        builder.HasIndex(l => l.InwardTransactionId);
    }
}

public class InwardTransactionLineConfiguration : IEntityTypeConfiguration<InwardTransactionLine>
{
    public void Configure(EntityTypeBuilder<InwardTransactionLine> builder)
    {
        builder.ToTable("InwardTransactionLines");

        builder.Property(l => l.RequestedQuantityBoxes).HasPrecision(14, 3);
        builder.Property(l => l.AllocatedQuantityBoxes).HasPrecision(14, 3);
        builder.Property(l => l.Remarks).HasMaxLength(500);

        builder.HasOne(l => l.Material)
            .WithMany()
            .HasForeignKey(l => l.MaterialId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(l => l.Putaways)
            .WithOne(p => p.InwardTransactionLine)
            .HasForeignKey(p => p.InwardTransactionLineId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class InwardLineVarianceConfiguration : IEntityTypeConfiguration<InwardLineVariance>
{
    public void Configure(EntityTypeBuilder<InwardLineVariance> builder)
    {
        builder.ToTable("InwardLineVariances");

        builder.Property(v => v.QuantityBoxes).HasPrecision(14, 3);
        builder.Property(v => v.FromRemainderBoxes).HasPrecision(14, 3);
        builder.Property(v => v.Remarks).HasMaxLength(500).IsRequired();
        builder.Property(v => v.CreatedByUserId).HasMaxLength(450);
        builder.Property(v => v.CreatedByUserName).HasMaxLength(256);
        builder.HasIndex(v => new { v.InwardTransactionId, v.Type });
        builder.HasIndex(v => v.InwardTransactionLineId);

        builder.HasOne(v => v.InwardTransaction)
            .WithMany()
            .HasForeignKey(v => v.InwardTransactionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(v => v.InwardTransactionLine)
            .WithMany()
            .HasForeignKey(v => v.InwardTransactionLineId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(v => v.Material)
            .WithMany()
            .HasForeignKey(v => v.MaterialId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(v => v.PalletPosition)
            .WithMany()
            .HasForeignKey(v => v.PalletPositionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(v => v.ActualMaterial)
            .WithMany()
            .HasForeignKey(v => v.ActualMaterialId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(v => v.DestinationPalletPosition)
            .WithMany()
            .HasForeignKey(v => v.DestinationPalletPositionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class InwardPutawayConfiguration : IEntityTypeConfiguration<InwardPutaway>
{
    public void Configure(EntityTypeBuilder<InwardPutaway> builder)
    {
        builder.ToTable("InwardPutaways");

        builder.Property(p => p.QuantityBoxes).HasPrecision(14, 3);
        builder.Property(p => p.AllocationReason).HasMaxLength(250);
        builder.Property(p => p.OverrideReason).HasMaxLength(250);
        builder.Property(p => p.ExcludedLocation).HasMaxLength(20);
        builder.Property(p => p.SuggestedQuantityBoxes).HasPrecision(14, 3);
        builder.Property(p => p.ConfirmedByUserId).HasMaxLength(450);
        builder.Property(p => p.ConfirmedByUserName).HasMaxLength(256);
        builder.Property(p => p.RowVersion).IsConcurrencyToken();
        builder.HasIndex(p => new { p.PalletPositionId, p.IsConfirmed });

        builder.HasOne(p => p.PalletPosition)
            .WithMany()
            .HasForeignKey(p => p.PalletPositionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
