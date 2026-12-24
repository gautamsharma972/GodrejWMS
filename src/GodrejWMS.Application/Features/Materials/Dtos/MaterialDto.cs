using GodrejWMS.Domain.Enums;

namespace GodrejWMS.Application.Features.Materials.Dtos;

public sealed record MaterialDto(
    int Id,
    long MaterialNumber,
    string Description,
    int? BrandId,
    string? BrandCode,
    string? BrandDescription,
    int? AopDescriptionId,
    string? AopCode,
    string? AopDescription,
    string DesignType,
    string? CharacteristicValue,
    int PackSize,
    decimal MrpPrice,
    decimal LengthMm,
    decimal WidthMm,
    decimal HeightMm,
    decimal VolumeMm3,
    decimal NetWeightKg,
    decimal GrossWeightKg,
    decimal BoxWeightKg,
    int PalletCapacityBoxes,
    decimal PalletWeightKg,
    int MovementTypeId,
    string MovementTypeCode,
    string MovementTypeName,
    int SeasonId,
    string SeasonCode,
    string SeasonName,
    int? PreferredZoneTypeId,
    string? PreferredZoneTypeName,
    bool RequirePreferredZone,
    bool IsActive,
    // Storage overrides on the material itself (null = use the AOP Description's value) ...
    StorageMode? StorageMode = null,
    int? MaxRackLevel = null,
    int? FloorPalletCapacityBoxes = null,
    // ... and the AOP Description's values they override.
    StorageMode? AopStorageMode = null,
    int? AopMaxRackLevel = null,
    int? AopFloorPalletCapacityBoxes = null,
    int StackNorm = 0)
{
    public StorageMode EffectiveStorageMode => StorageMode ?? AopStorageMode ?? Domain.Enums.StorageMode.RackAndFloor;
    public int? EffectiveMaxRackLevel => MaxRackLevel ?? AopMaxRackLevel;
    public int? EffectiveFloorPalletCapacityBoxes => FloorPalletCapacityBoxes ?? AopFloorPalletCapacityBoxes;
}

/// <summary>The storage overrides of a material, set exactly as given (null fields = use the AOP Description's value).
/// Commands take this as one optional value so callers that don't know about it leave the stored overrides alone.</summary>
public sealed record MaterialStorageOverride(StorageMode? StorageMode, int? MaxRackLevel, int? FloorPalletCapacityBoxes);

/// <summary>One parsed row from a MaterialMaster Excel import, before it is validated/persisted.</summary>
public sealed record MaterialImportRow(
    long MaterialNumber,
    string Description,
    string BrandCode,
    string AopCode,
    string DesignType,
    string? CharacteristicValue,
    int PackSize,
    decimal MrpPrice,
    decimal LengthMm,
    decimal WidthMm,
    decimal HeightMm,
    decimal NetWeightKg,
    decimal GrossWeightKg,
    int PalletCapacityBoxes,
    string MovementTypeCode,
    string SeasonCode,
    int RowNumber,
    // Optional trailing columns; null when the sheet has no such column (older files), "" when the cell is blank.
    string? StorageRuleText = null,
    string? HighestRackLevelText = null,
    string? FloorPalletSizeText = null);

/// <summary>One data row of the SAP-style material upload. Text is trimmed and upper-cased; dimensions are already in mm.
/// <see cref="MaterialNumber"/> is 0 when the Material Number cell holds no usable code.</summary>
public sealed record SapMaterialRow(
    int RowNumber,
    string MaterialNumberText,
    long MaterialNumber,
    string Description,
    decimal MrpPrice,
    int PackSize,
    string CharacteristicValue,
    decimal NetWeightKg,
    decimal GrossWeightKg,
    decimal LengthMm,
    decimal WidthMm,
    decimal HeightMm,
    string BrandCode,
    string AopText,
    int StackNorm);
