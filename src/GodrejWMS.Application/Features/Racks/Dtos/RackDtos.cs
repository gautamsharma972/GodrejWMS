namespace GodrejWMS.Application.Features.Racks.Dtos;

public sealed record RackDto(
    int Id,
    string Code,
    string? Name,
    int Columns,
    int FromColumn,
    int ToColumn,
    int Levels,
    decimal ShelfLengthMm,
    decimal ShelfWidthMm,
    decimal ShelfHeightMm,
    bool IsActive,
    int TotalPositions,
    int TotalCapacityBoxes,
    int OccupiedPositions,
    decimal OccupancyPercent,
    int LocationTypeId = GodrejWMS.Domain.Entities.LocationTypeIds.Rack,
    string LocationTypeName = "Rack",
    int TotalPallets = 0,
    int? MapRow = null,
    int? MapOrder = null,
    int WarehouseId = 0);

public sealed record PalletPositionDto(
    int Id,
    int RackId,
    string LocationCode,
    string? FlatLabel,
    int Column,
    int Level,
    int LocationTypeId,
    string LocationTypeCode,
    string LocationTypeName,
    int LocationSubtypeId,
    string LocationSubtypeCode,
    string LocationSubtypeName,
    int ZoneTypeId,
    string ZoneTypeCode,
    string ZoneTypeName,
    int DistancePriority,
    int MaxPallets,
    /// <summary>Null when the location is empty - capacity depends entirely on whichever
    /// material occupies it (MaxPallets x that material's Pallet Size), so it's undefined until
    /// something is stored there.</summary>
    int? CapacityBoxes,
    decimal OccupiedBoxes,
    decimal? FreeBoxes,
    bool IsFull,
    bool IsActive,
    IReadOnlyList<PalletPositionStockDto> Stock,
    IReadOnlyList<PalletPositionReservationDto>? PendingReservations = null,
    bool IsVirtual = false,
    string? VirtualStatus = null,
    // Floor (mixed-material) locations only: pallets in use, counted per material at its floor pallet size.
    int? PalletsUsed = null);

public sealed record PalletPositionReservationDto(
    string ReferenceNumber,
    long MaterialNumber,
    string MaterialDescription,
    string MfgMonthLabel,
    decimal QuantityBoxes);

public sealed record PalletPositionStockDto(
    long MaterialNumber,
    string MaterialDescription,
    string DesignType,
    string MfgMonthLabel,
    string StockSubtypeCode,
    string StockSubtypeName,
    decimal QuantityBoxes,
    int MaterialId = 0,
    int MfgMonth = 0);

public sealed record RackLayoutDto(
    int RackId,
    string RackCode,
    int Columns,
    int Levels,
    IReadOnlyList<PalletPositionDto> Positions);
