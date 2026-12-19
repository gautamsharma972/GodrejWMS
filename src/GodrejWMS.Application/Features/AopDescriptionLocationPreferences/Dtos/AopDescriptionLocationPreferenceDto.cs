namespace GodrejWMS.Application.Features.AopDescriptionLocationPreferences.Dtos;

public sealed record AopDescriptionLocationPreferenceDto(
    int Id,
    int AopDescriptionId,
    string AopCode,
    string? AopDescription,
    int WarehouseId,
    string WarehouseCode,
    int RackId,
    string RackCode,
    int FromPalletPositionId,
    string FromLocationCode,
    int ToPalletPositionId,
    string ToLocationCode,
    bool IsActive,
    /// <summary>1 = tried first. Ranges with the same priority are tried together, as before priorities existed.</summary>
    int Priority = 1,
    string LocationTypeName = "Rack",
    /// <summary>Set when the AOP's storage rule means put-away will skip part or all of this range.</summary>
    string? RuleWarning = null);

public sealed record AopLocationOptionDto(
    int Id,
    int WarehouseId,
    string WarehouseCode,
    int RackId,
    string RackCode,
    int Column,
    int Level,
    string LocationCode,
    string LocationTypeName = "Rack");
