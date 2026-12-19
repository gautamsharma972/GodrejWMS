using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Common;

/// <summary>Behaviour switches of one location type (see <see cref="LocationType"/>).</summary>
public sealed record LocationTypeBehaviour(int Id, string Code, bool AllowMixedMaterials, bool AllowPkmMixing, bool AutoPutaway, int? DefaultMaxPallets);

/// <summary>A material's storage rule after inheritance: Material value, else its AOP Description's, else no restriction.</summary>
public sealed record MaterialStorageRule(int MaterialId, StorageMode Mode, int? MaxRackLevel, int RackPalletCapacityBoxes,
    IReadOnlyDictionary<int, int> PalletSizeByLocationType, bool HasFloorPalletSize);

/// <summary>
/// The one place that answers, for a material and a location: may it be stored there, how many boxes make a pallet there,
/// and how much room is left. Loaded in bulk (location types plus the materials asked for) and then used in memory, so the
/// put-away engine, the change / confirm screens, maps and reports all agree.
///
/// Racks keep their historic behaviour exactly: one material per location, capacity Max Pallets x the Material Master
/// pallet size. Mixed-material types (FLOOR) count pallets instead (<see cref="PalletCapacityCalculator.PalletsFor"/>).
/// </summary>
public sealed class StorageRules
{
    private readonly Dictionary<int, LocationTypeBehaviour> _types;
    private readonly Dictionary<int, MaterialStorageRule> _materials;

    private StorageRules(Dictionary<int, LocationTypeBehaviour> types, Dictionary<int, MaterialStorageRule> materials)
    {
        _types = types;
        _materials = materials;
    }

    public static async Task<StorageRules> LoadAsync(IApplicationDbContext db, IEnumerable<int> materialIds, CancellationToken cancellationToken)
    {
        var types = await db.LocationTypes.AsNoTracking()
            .Select(t => new LocationTypeBehaviour(t.Id, t.Code, t.AllowMixedMaterials, t.AllowPkmMixing, t.AutoPutaway, t.DefaultMaxPallets))
            .ToDictionaryAsync(t => t.Id, cancellationToken);
        var rules = new StorageRules(types, []);
        await rules.LoadMaterialsAsync(db, materialIds, cancellationToken);
        return rules;
    }

    /// <summary>Adds materials not loaded yet (for example the other materials found in a location). Cheap when all are loaded.</summary>
    public async Task LoadMaterialsAsync(IApplicationDbContext db, IEnumerable<int> materialIds, CancellationToken cancellationToken)
    {
        var missing = materialIds.Where(id => !_materials.ContainsKey(id)).Distinct().ToList();
        if (missing.Count == 0)
        {
            return;
        }

        var materials = await db.Materials.AsNoTracking()
            .Where(m => missing.Contains(m.Id))
            .Select(m => new
            {
                m.Id, m.AopDescriptionId, m.PalletCapacityBoxes, m.StorageMode, m.MaxRackLevel,
                AopMode = m.AopDescription != null ? m.AopDescription.StorageMode : null,
                AopMaxLevel = m.AopDescription != null ? m.AopDescription.MaxRackLevel : null
            })
            .ToListAsync(cancellationToken);
        var aopIds = materials.Where(m => m.AopDescriptionId != null).Select(m => m.AopDescriptionId!.Value).Distinct().ToList();
        var sizes = await db.StoragePalletSizes.AsNoTracking()
            .Where(s => (s.MaterialId != null && missing.Contains(s.MaterialId.Value))
                || (s.AopDescriptionId != null && aopIds.Contains(s.AopDescriptionId.Value)))
            .Select(s => new { s.MaterialId, s.AopDescriptionId, s.LocationTypeId, s.PalletCapacityBoxes })
            .ToListAsync(cancellationToken);

        foreach (var m in materials)
        {
            var byType = new Dictionary<int, int>();
            foreach (var s in sizes.Where(s => s.AopDescriptionId != null && s.AopDescriptionId == m.AopDescriptionId))
            {
                byType[s.LocationTypeId] = s.PalletCapacityBoxes;
            }

            foreach (var s in sizes.Where(s => s.MaterialId == m.Id))
            {
                byType[s.LocationTypeId] = s.PalletCapacityBoxes; // the material's own size overrides its AOP Description's
            }

            _materials[m.Id] = new MaterialStorageRule(m.Id, m.StorageMode ?? m.AopMode ?? StorageMode.RackAndFloor,
                m.MaxRackLevel ?? m.AopMaxLevel, m.PalletCapacityBoxes, byType, byType.ContainsKey(LocationTypeIds.Floor));
        }
    }

    public MaterialStorageRule RuleOf(int materialId) =>
        _materials.TryGetValue(materialId, out var rule)
            ? rule
            : throw new InvalidOperationException($"Storage rules were not loaded for material id {materialId}.");

    public StorageMode ModeOf(int materialId) => RuleOf(materialId).Mode;

    public int? MaxRackLevelOf(int materialId) => RuleOf(materialId).MaxRackLevel;

    /// <summary>The behaviour of a location type. Rows the database may not have (isolated tests, an unexpected id) fall back to
    /// the behaviour every location had before types mattered, except FLOOR, which is mixed and off for automatic put-away.</summary>
    public LocationTypeBehaviour TypeOf(int locationTypeId) =>
        _types.TryGetValue(locationTypeId, out var type)
            ? type
            : locationTypeId == LocationTypeIds.Floor
                ? new LocationTypeBehaviour(locationTypeId, LocationTypeCodes.Floor, true, true, false, 3)
                : new LocationTypeBehaviour(locationTypeId, "?", false, true, true, null);

    public LocationTypeBehaviour TypeOf(PalletPosition position) => TypeOf(position.LocationTypeId);

    /// <summary>Virtual overflow and GIT locations are system locations: one pallet, never mixed, never restricted.</summary>
    public static bool IsSystemLocation(PalletPosition position) => position.IsVirtual || position.ZoneTypeId == ZoneTypeIds.Git;

    /// <summary>The location may hold several materials, each on its own pallet (FLOOR and other mixed types).</summary>
    public bool IsMixed(PalletPosition position) => !IsSystemLocation(position) && TypeOf(position).AllowMixedMaterials;

    /// <summary>Different PKMs of one material may share this location.</summary>
    public bool AllowsPkmMixing(PalletPosition position) => IsSystemLocation(position) || TypeOf(position).AllowPkmMixing;

    /// <summary>Inward put-away may suggest this location by itself (system locations follow their own rules elsewhere).</summary>
    public bool AllowsAutoPutaway(PalletPosition position) => IsSystemLocation(position) || TypeOf(position).AutoPutaway;

    /// <summary>Why the material may not be stored in this location, or null when it may. System locations are never restricted.</summary>
    public string? Restriction(int materialId, PalletPosition position)
    {
        if (IsSystemLocation(position))
        {
            return null;
        }

        var rule = RuleOf(materialId);
        var mixed = TypeOf(position).AllowMixedMaterials;
        if (rule.Mode == StorageMode.FloorOnly && !mixed)
        {
            return $"This material is stored on the floor only; {position.LocationCode} is not a floor location.";
        }

        if (rule.Mode == StorageMode.RackOnly && mixed)
        {
            return $"This material is stored in racks only; {position.LocationCode} is a floor location.";
        }

        if (rule.MaxRackLevel is { } maxLevel && position.LocationTypeId == LocationTypeIds.Rack && position.Level > maxLevel)
        {
            return $"This material may be stored up to rack level {LevelName(maxLevel)} only; {position.LocationCode} is level {LevelName(position.Level)}.";
        }

        return null;
    }

    /// <summary>Boxes of the material that make one pallet in this location: the size set for the location's type (material,
    /// then AOP Description), else the Material Master size. Racks always use the Material Master size, as before. A virtual
    /// location holding a floor-only material uses its floor size.</summary>
    public int PalletSize(int materialId, PalletPosition position)
    {
        var rule = RuleOf(materialId);
        if (IsSystemLocation(position))
        {
            return VirtualPalletSize(materialId);
        }

        return TypeOf(position).AllowMixedMaterials ? SizeFor(rule, position.LocationTypeId) : rule.RackPalletCapacityBoxes;
    }

    /// <summary>Boxes per pallet in a virtual overflow location: the floor size for a floor-only material, else the rack size.</summary>
    public int VirtualPalletSize(int materialId)
    {
        var rule = RuleOf(materialId);
        return rule.Mode == StorageMode.FloorOnly ? SizeFor(rule, LocationTypeIds.Floor) : rule.RackPalletCapacityBoxes;
    }

    /// <summary>Pallets in use in a mixed-material location for the given contents (stock, reservations and boxes still
    /// waiting to be picked), counted per material.</summary>
    public int PalletsUsed(PalletPosition position, IEnumerable<(int MaterialId, decimal Boxes)> contents) =>
        contents.GroupBy(c => c.MaterialId)
            .Sum(g => PalletCapacityCalculator.PalletsFor(g.Sum(c => c.Boxes), PalletSize(g.Key, position)));

    /// <summary>Boxes of the material the location can still take, given everything in it. Mixed-material locations count
    /// pallets; any other location keeps the historic rule (Max Pallets x this material's pallet size, less all boxes there).</summary>
    public decimal SpareBoxes(int materialId, PalletPosition position, IEnumerable<(int MaterialId, decimal Boxes)> contents)
    {
        var items = contents.ToList();
        var size = PalletSize(materialId, position);
        if (!IsMixed(position))
        {
            return PalletCapacityCalculator.EffectiveCapacityBoxes(position.MaxPallets, size) - items.Sum(c => c.Boxes);
        }

        var own = items.Where(c => c.MaterialId == materialId).Sum(c => c.Boxes);
        var others = PalletsUsed(position, items.Where(c => c.MaterialId != materialId));
        return PalletCapacityCalculator.MixedSpareBoxes(position.MaxPallets, others, own, size);
    }

    /// <summary>"Ground", "Level 1", ... as the Locations screen shows levels, with the location code ending.</summary>
    public static string LevelName(int level) => (level <= 1 ? "Ground" : $"Level {level - 1}") + $" (-{level:00})";

    private static int SizeFor(MaterialStorageRule rule, int locationTypeId) =>
        rule.PalletSizeByLocationType.TryGetValue(locationTypeId, out var size) && size > 0 ? size : rule.RackPalletCapacityBoxes;
}
