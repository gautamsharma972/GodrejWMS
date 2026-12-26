using GodrejWMS.Domain.Common;

namespace GodrejWMS.Domain.Entities;

/// <summary>A material-handling machine of a warehouse (reach truck, pallet truck ...), shown parked in the warehouse's charging area
/// in the Warehouse 3D view. <see cref="Model"/> picks the 3D model: reach, walkie (electric pallet truck), rider or hand.</summary>
public class WarehouseEquipment : AuditableEntity
{
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;

    public string Name { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    /// <summary>Parking order in the charging area, north to south.</summary>
    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;
}
