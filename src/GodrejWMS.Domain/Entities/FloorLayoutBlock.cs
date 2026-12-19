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
    Other = 9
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
}
