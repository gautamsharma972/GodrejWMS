using GodrejWMS.Domain.Common;

namespace GodrejWMS.Domain.Entities;

public enum FloorLayoutBlockKind
{
    /// <summary>A forklift gangway: drawn as a non-storage strip between bands or between the two sides of a band.</summary>
    Gangway = 0,
    /// <summary>The free (empty) pallet area.</summary>
    FreeArea = 1,
    /// <summary>The cage and export material area.</summary>
    Cage = 2,
    Office = 3,
    /// <summary>An emergency exit (a door in a wall).</summary>
    Exit = 4,
    /// <summary>The reach truck and fork lift charging area; the warehouse's equipment (<see cref="WarehouseEquipment"/>) is parked here.</summary>
    Charging = 5,
    Canteen = 6,
    Washroom = 7,
    /// <summary>A label written on the west staging strip beside the rack rows named in <see cref="FloorLayoutBlock.HoldsRackCodes"/>
    /// (e.g. "Staging · loading / unloading" in front of racks I and J). Holds nothing, takes no plan row.</summary>
    StripLabel = 8,
    Other = 9
}

public enum FloorLayoutSection
{
    /// <summary>On the plan grid with the floor areas (<see cref="FloorLayoutBlock.MapRow"/> / <see cref="FloorLayoutBlock.MapOrder"/>).</summary>
    Plan = 0,
    /// <summary>Below the floor area named in <see cref="Warehouse.MapAnnexBelowArea"/>, lined up with its locations:
    /// <see cref="FloorLayoutBlock.MapRow"/> is the row below that area (1 = right below it), <see cref="FloorLayoutBlock.StartColumn"/>
    /// the location the block starts at.</summary>
    Annex = 1
}

/// <summary>
/// A non-storage block drawn on the floor plan (Floor Map and Warehouse Heatmap): a gangway, the free pallet area, the cage and export
/// area, the office. It holds no stock. It sits on the same grid as the floor areas: <see cref="MapRow"/> is the plan row (floor areas
/// use <see cref="Rack.MapRow"/>), <see cref="MapOrder"/> orders the items left to right within the row.
/// </summary>
public class FloorLayoutBlock : AuditableEntity
{
    public int WarehouseId { get; set; }
    public Warehouse Warehouse { get; set; } = null!;

    public FloorLayoutBlockKind Kind { get; set; }

    public string Label { get; set; } = string.Empty;

    public int MapRow { get; set; }

    public int? MapOrder { get; set; }

    /// <summary>Width in location cells (one cell = one floor location). 0 = fill the rest of the row.</summary>
    public int Cells { get; set; }

    /// <summary>How many plan rows the block is as tall as (the free pallet area beside two floor rows is 2).</summary>
    public int RowSpan { get; set; } = 1;

    public bool IsActive { get; set; } = true;

    public FloorLayoutSection Section { get; set; } = FloorLayoutSection.Plan;

    /// <summary>Annex blocks: the location of the area above where the block starts (1 = its first location; 0 and -1 = the inner and
    /// outer half of the staging strip to its left). Plan blocks: null = placed left to right by <see cref="MapOrder"/>; 0 or -1 = in
    /// the west staging strip (loading bay) beside the row, e.g. an emergency exit in the west wall.</summary>
    public int? StartColumn { get; set; }

    /// <summary>Blocks that hold storage (aerosol cages): codes of the racks drawn inside, comma-separated, in order.</summary>
    public string? HoldsRackCodes { get; set; }

    /// <summary>The racks inside run north-south (side by side) instead of east-west.</summary>
    public bool Vertical { get; set; }
}
