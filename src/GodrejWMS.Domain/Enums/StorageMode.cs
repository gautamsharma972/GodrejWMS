namespace GodrejWMS.Domain.Enums;

/// <summary>Where a material may be stored. Set on the AOP Description and optionally overridden on the Material;
/// empty on both means <see cref="RackAndFloor"/>.</summary>
public enum StorageMode
{
    /// <summary>Racks first, then floor, then a virtual location.</summary>
    RackAndFloor = 0,

    /// <summary>Never on the floor.</summary>
    RackOnly = 1,

    /// <summary>Never in a rack, at any level.</summary>
    FloorOnly = 2
}
