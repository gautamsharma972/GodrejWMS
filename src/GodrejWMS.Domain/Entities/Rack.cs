using GodrejWMS.Domain.Common;

namespace GodrejWMS.Domain.Entities;

/// <summary>
/// A physical rack in the warehouse, identified by a single letter/short code (e.g. "A", "B"),
/// per the "Nomenclature of Pallet position" sheet. A rack is a grid of <see cref="PalletPosition"/>s
/// addressed by column and level.
/// </summary>
public class Rack : AuditableEntity
{
    public int WarehouseId { get; set; } = 1;
    public Warehouse Warehouse { get; set; } = null!;
    /// <summary>Short rack code, e.g. "A". Forms the prefix of every location code in this rack.</summary>
    public string Code { get; set; } = string.Empty;

    public string? Name { get; set; }

    /// <summary>Number of column bays in this rack segment (ToColumn - FromColumn + 1).</summary>
    public int Columns { get; set; }

    /// <summary>
    /// First column bay number generated for this rack segment. Lets two rack rows share the
    /// same Name (and thus the same location-code prefix) while covering different, non-overlapping
    /// column ranges - e.g. columns 1-5 on one row and 6-10 on another, both named "A".
    /// </summary>
    public int FromColumn { get; set; } = 1;

    /// <summary>Number of shelf levels, ground level up (the workbook example uses 5).</summary>
    public int Levels { get; set; }

    /// <summary>Rack shelf length in mm (warehouse standard: 2000).</summary>
    public decimal ShelfLengthMm { get; set; }

    /// <summary>Rack shelf width/depth in mm (warehouse standard: 2500).</summary>
    public decimal ShelfWidthMm { get; set; }

    /// <summary>Rack shelf height in mm (warehouse standard: 3600).</summary>
    public decimal ShelfHeightMm { get; set; }

    /// <summary>
    /// Starting value for the column term when deriving each generated
    /// <see cref="PalletPosition.DistancePriority"/> as
    /// <c>(Level - 1) * 10 + (StartingDistancePriority + Column - 1)</c>.
    /// </summary>
    public int StartingDistancePriority { get; set; } = 1;

    public bool IsActive { get; set; } = true;

    /// <summary>The hidden per-warehouse "OVERFLOW" rack that owns the virtual locations (a position needs a rack).
    /// It never appears in rack layouts, rack lists or physical capacity totals.</summary>
    public bool IsSystem { get; set; }

    /// <summary>Optional placement on the Warehouse Heatmap (row, then order within the row). Null = by code.</summary>
    public int? MapRow { get; set; }

    public int? MapOrder { get; set; }

    /// <summary>Floor areas crossed by the warehouse's cross gangway (<see cref="Warehouse.MapGangwayAfterColumn"/>): the number of
    /// floor locations before it. Null = the gangway does not cross this area.</summary>
    public int? MapGangwayAfter { get; set; }

    public ICollection<PalletPosition> PalletPositions { get; set; } = new List<PalletPosition>();
}
