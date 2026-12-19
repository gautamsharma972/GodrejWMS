using GodrejWMS.Domain.Enums;

namespace GodrejWMS.Application.Features.AopDescriptions.Dtos;

/// <param name="StorageMode">Default storage rule for the AOP's materials; null = racks and floor.</param>
/// <param name="MaxRackLevel">Highest rack level (1 = Ground, -01); null = no limit.</param>
/// <param name="FloorPalletCapacityBoxes">Boxes per pallet on the floor; null = each material's Material Master pallet size.</param>
public sealed record AopDescriptionDto(
    int Id,
    string Code,
    string? Description,
    bool IsActive,
    StorageMode? StorageMode = null,
    int? MaxRackLevel = null,
    int? FloorPalletCapacityBoxes = null,
    int MaterialCount = 0);
