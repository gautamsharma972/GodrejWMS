using GodrejWMS.Application.Common;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Domain.Services;
using GodrejWMS.Infrastructure.Persistence;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>The shared storage rules: inheritance from the AOP Description, floor pallet sizes, mixed-material pallet counting,
/// rack level limits and the per-type PKM switch. Racks must keep the historic capacity formula exactly.</summary>
public class StorageRulesTests
{
    private sealed record World(AppDbContext Db, AopDescription Aop, Material Inherits, Material Overrides, Material Plain,
        PalletPosition Rack1, PalletPosition Rack4, PalletPosition Floor, PalletPosition Virtual);

    private static async Task<World> SeedAsync()
    {
        var db = TestDbContextFactory.Create();
        db.LocationTypes.AddRange(
            new LocationType { Id = LocationTypeIds.Rack, Code = "Rack", DisplayName = "Rack", AllowPkmMixing = false, AutoPutaway = true },
            new LocationType { Id = LocationTypeIds.Floor, Code = "Floor", DisplayName = "Floor", AllowMixedMaterials = true, AllowPkmMixing = true, DefaultMaxPallets = 3 });
        var aop = new AopDescription { Code = "SOAP", StorageMode = StorageMode.RackAndFloor, MaxRackLevel = 3 };
        db.AopDescriptions.Add(aop);
        var inherits = NewMaterial(1, aop, 40);
        var overrides = NewMaterial(2, aop, 50);
        overrides.StorageMode = StorageMode.FloorOnly;
        var plain = NewMaterial(3, null, 24);
        db.Materials.AddRange(inherits, overrides, plain);
        await db.SaveChangesAsync();
        db.StoragePalletSizes.AddRange(
            new StoragePalletSize { AopDescriptionId = aop.Id, LocationTypeId = LocationTypeIds.Floor, PalletCapacityBoxes = 60 },
            new StoragePalletSize { MaterialId = overrides.Id, LocationTypeId = LocationTypeIds.Floor, PalletCapacityBoxes = 80 });

        var rack = new Rack { Code = "A", Name = "A", Columns = 1, Levels = 6 };
        var rack1 = Position(rack, "A-01-01", 1, LocationTypeIds.Rack, 1);
        var rack4 = Position(rack, "A-01-04", 4, LocationTypeIds.Rack, 1);
        var floorArea = new Rack { Code = "FL", Name = "FL", Columns = 1, Levels = 1 };
        var floor = Position(floorArea, "FL-01-01", 1, LocationTypeIds.Floor, 3);
        var overflow = new Rack { Code = "OV1", Name = "OV", IsSystem = true, Levels = 1 };
        var virt = Position(overflow, "VL-GCPL-000001", 1, LocationTypeIds.Virtual, 1);
        virt.IsVirtual = true;
        virt.ZoneTypeId = ZoneTypeIds.Overflow;
        db.Racks.AddRange(rack, floorArea, overflow);
        await db.SaveChangesAsync();
        return new World(db, aop, inherits, overrides, plain, rack1, rack4, floor, virt);
    }

    private static PalletPosition Position(Rack rack, string code, int level, int type, int pallets)
    {
        var p = new PalletPosition { Column = 1, Level = level, LocationCode = code, LocationTypeId = type, MaxPallets = pallets };
        rack.PalletPositions.Add(p);
        return p;
    }

    private static Material NewMaterial(long number, AopDescription? aop, int palletSize) => new()
    {
        MaterialNumber = number, Description = $"M{number}", DesignType = "D", PackSize = 24, GrossWeightKg = 0.5m,
        LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = palletSize, SeasonId = SeasonIds.Rainy, AopDescription = aop
    };

    private static Task<StorageRules> Load(World w) =>
        StorageRules.LoadAsync(w.Db, [w.Inherits.Id, w.Overrides.Id, w.Plain.Id], CancellationToken.None);

    [Fact]
    public async Task Rules_AreInheritedFromTheAop_AndTheMaterialOverrides()
    {
        var w = await SeedAsync();
        var rules = await Load(w);

        Assert.Equal((StorageMode.RackAndFloor, 3), (rules.ModeOf(w.Inherits.Id), rules.MaxRackLevelOf(w.Inherits.Id)));
        Assert.Equal((StorageMode.FloorOnly, 3), (rules.ModeOf(w.Overrides.Id), rules.MaxRackLevelOf(w.Overrides.Id)));
        Assert.Equal((StorageMode.RackAndFloor, (int?)null), (rules.ModeOf(w.Plain.Id), rules.MaxRackLevelOf(w.Plain.Id)));
    }

    [Fact]
    public async Task PalletSize_RackKeepsTheMaterialMaster_FloorUsesTheTypeSize()
    {
        var w = await SeedAsync();
        var rules = await Load(w);

        Assert.Equal(40, rules.PalletSize(w.Inherits.Id, w.Rack1));   // rack: Material Master, unchanged
        Assert.Equal(60, rules.PalletSize(w.Inherits.Id, w.Floor));   // floor: the AOP Description's floor size
        Assert.Equal(80, rules.PalletSize(w.Overrides.Id, w.Floor));  // the material's own floor size wins
        Assert.Equal(24, rules.PalletSize(w.Plain.Id, w.Floor));      // no floor size: Material Master fallback
        Assert.Equal(80, rules.PalletSize(w.Overrides.Id, w.Virtual)); // floor-only material overflows at its floor size
        Assert.Equal(40, rules.PalletSize(w.Inherits.Id, w.Virtual));  // everyone else at the rack size, as before
        Assert.False(rules.RuleOf(w.Plain.Id).HasFloorPalletSize);
    }

    [Fact]
    public async Task Restriction_FloorOnly_RackOnly_AndHighestLevel()
    {
        var w = await SeedAsync();
        w.Plain.StorageMode = StorageMode.RackOnly;
        await w.Db.SaveChangesAsync();
        var rules = await Load(w);

        Assert.Null(rules.Restriction(w.Inherits.Id, w.Rack1));
        Assert.Contains("up to rack level Level 2 (-03)", rules.Restriction(w.Inherits.Id, w.Rack4));
        Assert.Null(rules.Restriction(w.Inherits.Id, w.Floor));
        Assert.Contains("floor only", rules.Restriction(w.Overrides.Id, w.Rack1));
        Assert.Null(rules.Restriction(w.Overrides.Id, w.Floor));
        Assert.Contains("racks only", rules.Restriction(w.Plain.Id, w.Floor));
        Assert.Null(rules.Restriction(w.Overrides.Id, w.Virtual)); // system locations are never restricted
    }

    [Fact]
    public async Task Floor_CountsPalletsPerMaterial_AndMixesMaterials()
    {
        var w = await SeedAsync();
        var rules = await Load(w);

        // Inherits: 70 boxes at 60 = 2 pallets. Plain: 10 boxes at 24 = 1 pallet. 3 of 3 used.
        (int, decimal)[] contents = [(w.Inherits.Id, 70), (w.Plain.Id, 10)];
        Assert.Equal(3, rules.PalletsUsed(w.Floor, contents));
        Assert.Equal(0, rules.SpareBoxes(w.Overrides.Id, w.Floor, contents)); // a third material: no free pallet
        Assert.Equal(50, rules.SpareBoxes(w.Inherits.Id, w.Floor, contents)); // fills its own part-used pallet: 2 x 60 - 70
        Assert.Equal(14, rules.SpareBoxes(w.Plain.Id, w.Floor, contents));    // 24 - 10
        Assert.Equal(160, rules.SpareBoxes(w.Overrides.Id, w.Floor, [(w.Inherits.Id, 30)])); // 2 free pallets x 80
    }

    [Fact]
    public async Task Rack_KeepsTheHistoricFormula()
    {
        var w = await SeedAsync();
        var rules = await Load(w);

        Assert.Equal(PalletCapacityCalculator.EffectiveCapacityBoxes(w.Rack1, w.Inherits) - 15,
            rules.SpareBoxes(w.Inherits.Id, w.Rack1, [(w.Inherits.Id, 15)]));
        Assert.False(rules.IsMixed(w.Rack1));
        Assert.True(rules.IsMixed(w.Floor));
        Assert.False(rules.IsMixed(w.Virtual));
    }

    [Fact]
    public async Task PkmMixing_AndAutoPutaway_FollowTheLocationType()
    {
        var w = await SeedAsync();
        var rules = await Load(w);

        Assert.False(rules.AllowsPkmMixing(w.Rack1));
        Assert.True(rules.AllowsPkmMixing(w.Floor));
        Assert.True(rules.AllowsAutoPutaway(w.Rack1));
        Assert.False(rules.AllowsAutoPutaway(w.Floor)); // FLOOR starts switched off
        Assert.True(rules.AllowsAutoPutaway(w.Virtual));
    }

    [Fact]
    public async Task MissingTypeRows_BehaveAsBeforeTypesMattered()
    {
        var db = TestDbContextFactory.Create();
        var rules = await StorageRules.LoadAsync(db, [], CancellationToken.None);
        var rackType = rules.TypeOf(LocationTypeIds.Rack);
        Assert.Equal((false, true, true), (rackType.AllowMixedMaterials, rackType.AllowPkmMixing, rackType.AutoPutaway));
        Assert.True(rules.TypeOf(LocationTypeIds.Floor).AllowMixedMaterials);
    }

    [Theory]
    [InlineData(0, 40, 0)]
    [InlineData(1, 40, 1)]
    [InlineData(40, 40, 1)]
    [InlineData(41, 40, 2)]
    public void PalletsFor_RoundsUp(decimal boxes, int size, int expected) =>
        Assert.Equal(expected, PalletCapacityCalculator.PalletsFor(boxes, size));
}
