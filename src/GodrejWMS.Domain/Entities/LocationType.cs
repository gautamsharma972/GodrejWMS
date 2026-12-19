using GodrejWMS.Domain.Common;

namespace GodrejWMS.Domain.Entities;

public class LocationType : AuditableEntity
{
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>One location may hold several materials, each on its own pallet (FLOOR). Capacity is then counted in pallets:
    /// for each material, its boxes divided by its pallet size for this type, rounded up. When false (RACK) a location holds
    /// one material and the historic capacity formula applies unchanged.</summary>
    public bool AllowMixedMaterials { get; set; }

    /// <summary>Different PKMs (manufacturing months) of the same material may share a location of this type. Replaces the
    /// warehouse-wide switch (<see cref="Warehouse.AllowPkmMixing"/>, no longer read).</summary>
    public bool AllowPkmMixing { get; set; } = true;

    /// <summary>Inward put-away may suggest locations of this type automatically. Off = only chosen by hand. This is the
    /// go-live switch for FLOOR and every newer type.</summary>
    public bool AutoPutaway { get; set; }

    /// <summary>Pallets a new location of this type holds unless set otherwise (FLOOR: 3). Null = no default.</summary>
    public int? DefaultMaxPallets { get; set; }
}

public static class LocationTypeIds
{
    /// <summary>The most columns one rack segment may span. A floor area (one line per column) may be longer, e.g. a 52-line floor.</summary>
    public static int MaxColumnsPerArea(int locationTypeId) => locationTypeId == Floor ? 100 : 50;

    public const int Rack = 1;
    public const int Pallet = 2;
    public const int Floor = 3;
    public const int Yard = 4;

    // System types added with FLOOR support. Reserved ids far above the auto-increment range, for the same reason as
    // ZoneTypeIds.Overflow: a type an admin created earlier may already use the next free id.
    public const int Virtual = 9100;
    public const int Bin = 9101;
    public const int Bulk = 9102;
    public const int Cage = 9103;
    public const int Dock = 9104;
    public const int Qc = 9105;
    public const int Shelf = 9106;
    public const int Staging = 9107;
    public const int Storage = 9108;
}

public static class LocationTypeCodes
{
    public const string Rack = "Rack";
    public const string Pallet = "Pallet";
    public const string Floor = "Floor";
    public const string Yard = "Yard";
    public const string Virtual = "Virtual";
    public const string Bin = "Bin";
    public const string Bulk = "Bulk";
    public const string Cage = "Cage";
    public const string Dock = "Dock";
    public const string Qc = "QC";
    public const string Shelf = "Shelf";
    public const string Staging = "Staging";
    public const string Storage = "Storage";

    /// <summary>The types the startup runner keeps present. Deleting one would only bring it back at the next start, so they are deactivated instead.</summary>
    public static readonly IReadOnlySet<string> BuiltIn = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Rack, Pallet, Floor, Yard, Virtual, Bin, Bulk, Cage, Dock, Qc, Shelf, Staging, Storage
    };
}
