using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace GodrejWMS.Application.Common.Interfaces;

/// <summary>
/// Persistence seam the Application layer codes against, so it never takes a compile-time
/// dependency on EF Core or MySQL — those live entirely in Infrastructure.
/// </summary>
public interface IApplicationDbContext : IAsyncDisposable
{
    DbSet<Warehouse> Warehouses { get; }
    DbSet<UserWarehouse> UserWarehouses { get; }
    DbSet<BrandPickerAssignment> BrandPickerAssignments { get; }
    DbSet<ProductivitySettings> ProductivitySettings { get; }
    DbSet<UserRegion> UserRegions { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<OrganizationSettings> OrganizationSettings { get; }
    DbSet<AiUsageLog> AiUsageLogs { get; }
    DbSet<AiActionLog> AiActionLogs { get; }
    DbSet<AiScheduledReport> AiScheduledReports { get; }
    DbSet<AiScheduledRun> AiScheduledRuns { get; }
    DbSet<Material> Materials { get; }
    DbSet<Brand> Brands { get; }
    DbSet<AopDescriptionLocationPreference> AopDescriptionLocationPreferences { get; }
    DbSet<AopDescription> AopDescriptions { get; }

    DbSet<DesignType> DesignTypes { get; }

    DbSet<SeasonMonthMap> SeasonMonthMaps { get; }

    DbSet<LocationSubtype> LocationSubtypes { get; }
    DbSet<SkuMovementType> SkuMovementTypes { get; }
    DbSet<PlantType> PlantTypes { get; }
    DbSet<Plant> Plants { get; }
    DbSet<WarehouseCategory> WarehouseCategories { get; }
    DbSet<Region> Regions { get; }
    DbSet<State> States { get; }
    DbSet<City> Cities { get; }
    DbSet<ZoneType> ZoneTypes { get; }
    DbSet<LocationType> LocationTypes { get; }
    DbSet<StoragePalletSize> StoragePalletSizes { get; }
    DbSet<FloorLayoutBlock> FloorLayoutBlocks { get; }
    DbSet<WarehouseEquipment> WarehouseEquipment { get; }
    DbSet<Season> Seasons { get; }

    DbSet<Rack> Racks { get; }

    DbSet<PalletPosition> PalletPositions { get; }

    DbSet<StockBatch> StockBatches { get; }

    DbSet<ActivityLog> ActivityLogs { get; }

    DbSet<InwardTransaction> InwardTransactions { get; }

    DbSet<InwardTransactionLine> InwardTransactionLines { get; }

    DbSet<InwardUnsavedLine> InwardUnsavedLines { get; }

    DbSet<InwardPutaway> InwardPutaways { get; }

    DbSet<InwardLineVariance> InwardLineVariances { get; }

    DbSet<PulloutTransaction> PulloutTransactions { get; }

    DbSet<PulloutTransactionLine> PulloutTransactionLines { get; }

    DbSet<PulloutPick> PulloutPicks { get; }

    DbSet<MovementReason> MovementReasons { get; }

    DbSet<StockMovement> StockMovements { get; }

    DbSet<StockLedgerEntry> StockLedgerEntries { get; }

    DbSet<VirtualLocationSequence> VirtualLocationSequences { get; }

    DbSet<VirtualLocationLog> VirtualLocationLogs { get; }

    DbSet<InventoryAdjustment> InventoryAdjustments { get; }

    DbSet<InventoryAdjustmentLine> InventoryAdjustmentLines { get; }

    DbSet<CycleCountBatch> CycleCountBatches { get; }

    DbSet<CycleCountBatchRack> CycleCountBatchRacks { get; }

    DbSet<CycleCountCard> CycleCountCards { get; }

    DbSet<CycleCountHistory> CycleCountHistory { get; }

    DbSet<CycleCountReview> CycleCountReviews { get; }

    DbSet<MaterialConversion> MaterialConversions { get; }

    DbSet<MaterialConversionLine> MaterialConversionLines { get; }

    ChangeTracker ChangeTracker { get; }

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
