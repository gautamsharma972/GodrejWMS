namespace GodrejWMS.Application.Features.StockMaster.Dtos;

/// <summary>One row of an Inventory Master upload: Material Code, Total Stock in CFB, Mfg Month,
/// Pallet Position, read from the same column positions <see cref="StockMasterRowDto"/> is
/// exported to - the description/design-type/velocity/season/active columns are informational
/// only on import since they're derived from the Material master, not stored per stock batch.</summary>
public sealed record StockMasterImportRow(
    long MaterialNumber,
    decimal QuantityBoxes,
    string MfgMonthText,
    string PalletPositionCode,
    int RowNumber,
    string? InvalidMaterialCode = null);

/// <summary>Mirrors "Format inventory master" / "Format invent pullout-download": Material Code, Material Desc.,
/// Design Type, Total Stock in CFB, Mfg Month, Pallet Position.</summary>
public sealed record StockMasterRowDto(
    long MaterialNumber,
    string MaterialDescription,
    string DesignType,
    decimal QuantityBoxes,
    string MfgMonthLabel,
    string PalletPositionCode,
    string MovementTypeCode = "SlowMoving",
    string MovementTypeName = "Slow-moving",
    string SeasonCode = "Rainy",
    string SeasonName = "Rainy",
    bool IsActive = true,
    int StockBatchId = 0,
    int MaterialId = 0,
    int PalletPositionId = 0,
    int MfgMonth = 0,
    string StockSubtypeName = "Good",
    bool IsVirtualLocation = false,
    int StockSubtypeId = 1,
    /// <summary>IN-STOCK / GIT-IN / GIT-OUT (see <c>StockFlowStatus</c>); IN-STOCK unless the grid asked for flow status.</summary>
    string StockStatus = "IN-STOCK");

/// <summary>Dashboard figures (web and app).</summary>
/// <param name="PendingPutawayTransactions">GRNs awaiting confirmation: locations still to be put away by the picker or waiting for the supervisor's Confirm
/// (same rule as the Pending Confirmation report).</param>
/// <param name="PendingPulloutTransactions">Posted pullouts waiting for Loading Completed (same rule as the Pending Confirmation report).</param>
/// <param name="PendingPutawayBoxes">Boxes the picker has not put away yet (still on the vehicle).</param>
/// <param name="ReservedLocationCount">Locations those boxes are waiting for.</param>
/// <param name="ExceptionLineCount">Partial or failed lines of open work: GRNs not confirmed and pullouts not loading-completed, rejected ones left out.</param>
/// <param name="TodayConfirmedBoxes">Boxes the pickers put away today.</param>
/// <param name="TodayPickedBoxes">Boxes the pickers picked today.</param>
/// <param name="TodayPulloutBoxes">Boxes ordered on today's pullouts (allocated at upload).</param>
/// <param name="PutawayQueueTransactions">GRNs with at least one location still to be put away by the picker.</param>
/// <param name="TodayLoadingCompletedTransactions">Pullouts whose Loading Completed was pressed today.</param>
/// <param name="TodayLoadingCompletedBoxes">Boxes of those pullouts.</param>
public sealed record StockSummaryDto(
    int TotalRacks,
    int TotalPalletPositions,
    int OccupiedPalletPositions,
    decimal OccupancyPercent,
    int TotalCapacityBoxes,
    decimal TotalStockBoxes,
    int TotalActiveMaterials,
    int PendingPutawayTransactions,
    int PendingPulloutTransactions,
    decimal PendingPutawayBoxes,
    int ReservedLocationCount,
    int ExceptionLineCount,
    int TodayInwardTransactions,
    decimal TodayInwardBoxes,
    decimal TodayConfirmedBoxes,
    int TodayPulloutTransactions,
    decimal TodayPickedBoxes,
    decimal TodayPulloutBoxes,
    int FullLocationCount,
    decimal FreeCapacityBoxes,
    int LowStockLocationCount,
    int EmptyLocationCount = 0,
    int EmptyCapacityBoxes = 0,
    int DefaultPalletCapacityBoxes = 0,
    int VirtualLocationsInUse = 0,
    decimal VirtualStockBoxes = 0,
    int PutawayQueueTransactions = 0,
    int TodayLoadingCompletedTransactions = 0,
    decimal TodayLoadingCompletedBoxes = 0);

public sealed record LowStockLocationDto(
    int MaterialId,
    long MaterialNumber,
    string MaterialDescription,
    int MfgMonth,
    string MfgMonthLabel,
    int PalletPositionId,
    string LocationCode,
    decimal QuantityBoxes,
    decimal MrpPrice,
    int PalletCapacityBoxes,
    decimal ThresholdBoxes);

public sealed record LowStockMovementImportRow(
    long MaterialNumber,
    string MfgMonthText,
    string SourceLocationCode,
    string DestinationLocationCode,
    decimal QuantityBoxes,
    string ReasonCode,
    int RowNumber);
