using GodrejWMS.Domain.Common;

namespace GodrejWMS.Domain.Entities;

/// <summary>Boxes per pallet of a material in locations of one type (for example FLOOR), when it differs from the
/// Material Master pallet size (<see cref="Material.PalletCapacityBoxes"/>, which stays the rack size and the fallback).
/// Exactly one of <see cref="AopDescriptionId"/> (default for every material of the AOP Description) or
/// <see cref="MaterialId"/> (override for one material) is set.</summary>
public class StoragePalletSize : AuditableEntity
{
    public int? AopDescriptionId { get; set; }
    public AopDescription? AopDescription { get; set; }

    public int? MaterialId { get; set; }
    public Material? Material { get; set; }

    public int LocationTypeId { get; set; }
    public LocationType LocationType { get; set; } = null!;

    public int PalletCapacityBoxes { get; set; }
}
