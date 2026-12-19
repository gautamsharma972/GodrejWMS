using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>
/// Put-away with floor storage (step 3): the order racks -> floor -> virtual, the three storage rules, the highest rack level,
/// several materials sharing a floor location by pallet, boxes waiting to be picked on the floor, the floor's automatic
/// put-away switch, PKM mixing by location type and AOP mapping priority.
/// Layout: rack A (1 column x 4 levels, 1 pallet each) and floor area FL (2 locations, 3 pallets each).
/// Material A: 40 per pallet in racks, 60 on the floor (set on its AOP Description). Material B: 30 everywhere.
/// </summary>
public class FloorPutawayTests
{
    private const int Pkm = 202611;

    private sealed record World(AppDbContext Db, Material A, Material B, AopDescription Aop, LocationType Floor)
    {
        public PalletPosition At(string code) => Db.PalletPositions.Single(p => p.LocationCode == code);

        public Task<InwardAllocationResult> Allocate(Material material, decimal boxes, bool overflow = false, int? pkm = Pkm) =>
            new PalletAllocationService(Db, new Clock()).AllocateAsync(material.Id, boxes, pkm, 1, allowVirtualOverflow: overflow);

        public async Task Stock(Material material, string code, decimal boxes, int pkm = Pkm)
        {
            Db.StockBatches.Add(new StockBatch { MaterialId = material.Id, PalletPositionId = At(code).Id, MfgMonth = pkm, QuantityBoxes = boxes });
            await Db.SaveChangesAsync();
        }

        public async Task Set(Material material, StorageMode? mode = null, int? maxLevel = null)
        {
            material.StorageMode = mode;
            material.MaxRackLevel = maxLevel;
            await Db.SaveChangesAsync();
        }
    }

    private static async Task<World> SeedAsync()
    {
        var db = TestDbContextFactory.Create();
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GCPL", Name = "GCPL", AllowPkmMixing = true });
        var floorType = new LocationType
        {
            Id = LocationTypeIds.Floor, Code = "Floor", DisplayName = "Floor", AllowMixedMaterials = true, AllowPkmMixing = true, AutoPutaway = true, DefaultMaxPallets = 3
        };
        db.LocationTypes.AddRange(
            new LocationType { Id = LocationTypeIds.Rack, Code = "Rack", DisplayName = "Rack", AllowPkmMixing = false, AutoPutaway = true },
            floorType,
            new LocationType { Id = LocationTypeIds.Virtual, Code = "Virtual", DisplayName = "Virtual", AllowPkmMixing = true, AutoPutaway = true });

        var rack = new Rack { Code = "A", Name = "A", Columns = 1, Levels = 4, WarehouseId = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var level = 1; level <= 4; level++)
        {
            rack.PalletPositions.Add(new PalletPosition { Column = 1, Level = level, LocationCode = $"A-01-{level:00}", MaxPallets = 1, LocationTypeId = LocationTypeIds.Rack });
        }

        var floor = new Rack { Code = "FL", Name = "FL", Columns = 2, Levels = 1, WarehouseId = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var column = 1; column <= 2; column++)
        {
            floor.PalletPositions.Add(new PalletPosition { Column = column, Level = 1, LocationCode = $"FL-{column:00}-01", MaxPallets = 3, LocationTypeId = LocationTypeIds.Floor });
        }

        var aop = new AopDescription { Code = "SOAP" };
        var a = NewMaterial(40000001, 40, aop);
        var b = NewMaterial(40000002, 30, null);
        db.AddRange(rack, floor, a, b);
        await db.SaveChangesAsync();
        db.StoragePalletSizes.Add(new StoragePalletSize { AopDescriptionId = aop.Id, LocationTypeId = LocationTypeIds.Floor, PalletCapacityBoxes = 60 });
        await db.SaveChangesAsync();
        return new World(db, a, b, aop, floorType);
    }

    private static Material NewMaterial(long number, int palletSize, AopDescription? aop) => new()
    {
        MaterialNumber = number, Description = $"M{number}", DesignType = "D", PackSize = 24, GrossWeightKg = 0.5m, LengthMm = 100,
        WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = palletSize, SeasonId = SeasonIds.Rainy, AopDescription = aop
    };

    private static decimal On(InwardAllocationResult result, string code) => result.Lines.Where(l => l.LocationCode == code).Sum(l => l.QuantityBoxes);

    [Fact]
    public async Task RackAndFloor_UsesTheFloorOnlyWhenTheRacksAreFull()
    {
        var w = await SeedAsync();

        var result = await w.Allocate(w.A, 200);

        Assert.Equal(AllocationStatus.Fulfilled, result.Status);
        Assert.Equal(160, result.Lines.Where(l => l.LocationCode.StartsWith("A-")).Sum(l => l.QuantityBoxes));
        Assert.Equal(40, On(result, "FL-01-01"));
    }

    [Fact]
    public async Task FloorOnly_SkipsRacks_AndOverflowsAtTheFloorPalletSize()
    {
        var w = await SeedAsync();
        await w.Set(w.A, StorageMode.FloorOnly);

        var result = await w.Allocate(w.A, 450, overflow: true);

        Assert.DoesNotContain(result.Lines, l => l.LocationCode.StartsWith("A-"));
        Assert.Equal((180m, 180m), (On(result, "FL-01-01"), On(result, "FL-02-01"))); // 3 pallets x 60 each
        Assert.Equal([60m, 30m], result.OverflowChunks!);
    }

    [Fact]
    public async Task RackOnly_NeverUsesTheFloor_AndOverflowsAtTheRackPalletSize()
    {
        var w = await SeedAsync();
        await w.Set(w.B, StorageMode.RackOnly);

        var result = await w.Allocate(w.B, 200, overflow: true);

        Assert.DoesNotContain(result.Lines, l => l.LocationCode.StartsWith("FL-"));
        Assert.Equal(120, result.Lines.Sum(l => l.QuantityBoxes));
        Assert.Equal([30m, 30m, 20m], result.OverflowChunks!);
    }

    [Fact]
    public async Task HighestLevel_AllowsMinus03_BlocksMinus04_EvenForATopUp()
    {
        var w = await SeedAsync();
        await w.Set(w.B, maxLevel: 3);
        await w.Stock(w.B, "A-01-04", 10); // left there before the rule existed

        var result = await w.Allocate(w.B, 100);

        Assert.Equal(0, On(result, "A-01-04"));
        Assert.Equal(90, On(result, "A-01-01") + On(result, "A-01-02") + On(result, "A-01-03"));
        Assert.Equal(10, On(result, "FL-01-01"));
    }

    [Fact]
    public async Task Floor_SharesALocationByPallet_AndFillsSharedLocationsFirst()
    {
        var w = await SeedAsync();
        await w.Set(w.A, StorageMode.FloorOnly);
        await w.Stock(w.B, "FL-02-01", 30); // B takes 1 of FL-02-01's 3 pallets

        var result = await w.Allocate(w.A, 150);

        Assert.Equal(120, On(result, "FL-02-01")); // the 2 free pallets at A's floor size
        Assert.Contains(result.Lines, l => l.LocationCode == "FL-02-01" && l.Reason == "Free pallet in a shared floor location");
        Assert.Equal(30, On(result, "FL-01-01"));
    }

    [Fact]
    public async Task Floor_PalletsWaitingToBePicked_StillCountAsOccupied()
    {
        var w = await SeedAsync();
        await w.Set(w.A, StorageMode.FloorOnly);
        await w.Stock(w.B, "FL-01-01", 60); // 2 pallets of B in the books ...
        AddOpenPick(w, w.B, "FL-01-01", 30); // ... plus 1 pallet already deducted but not picked yet: full
        AddOpenPick(w, w.B, "FL-02-01", 30); // 1 pallet waiting, 2 free
        await w.Db.SaveChangesAsync();

        var result = await w.Allocate(w.A, 200);

        Assert.Equal(0, On(result, "FL-01-01"));
        Assert.Equal(120, On(result, "FL-02-01"));
        Assert.Equal(AllocationStatus.Partial, result.Status);
    }

    [Fact]
    public async Task Floor_SwitchedOffForAutomaticPutaway_IsNotSuggested_AndTheRemarkSaysWhy()
    {
        var w = await SeedAsync();
        await w.Set(w.A, StorageMode.FloorOnly);
        w.Floor.AutoPutaway = false;
        await w.Db.SaveChangesAsync();

        var result = await w.Allocate(w.A, 50);

        Assert.Equal(AllocationStatus.Failed, result.Status);
        Assert.Contains("floor-only", result.Remarks);
        Assert.Contains("switched off for automatic put-away", result.Remarks);
    }

    [Theory]
    [InlineData(true, "FL-01-01")]
    [InlineData(false, "FL-02-01")]
    public async Task Floor_PkmMixing_FollowsTheFloorType_NotTheRackType(bool floorAllowsPkmMixing, string expected)
    {
        var w = await SeedAsync();
        await w.Set(w.A, StorageMode.FloorOnly);
        w.Floor.AllowPkmMixing = floorAllowsPkmMixing;
        await w.Db.SaveChangesAsync();
        await w.Stock(w.A, "FL-01-01", 20, pkm: 202601);

        var result = await w.Allocate(w.A, 50, pkm: 202602);

        Assert.Equal(50, On(result, expected));
    }

    [Fact]
    public async Task AopMapping_PriorityOneRangeFirst_ThenPriorityTwo()
    {
        var w = await SeedAsync();
        w.Db.AopDescriptionLocationPreferences.AddRange(
            new AopDescriptionLocationPreference { AopDescriptionId = w.Aop.Id, FromPalletPositionId = w.At("A-01-01").Id, ToPalletPositionId = w.At("A-01-02").Id, Priority = 2, IsActive = true },
            new AopDescriptionLocationPreference { AopDescriptionId = w.Aop.Id, FromPalletPositionId = w.At("A-01-03").Id, ToPalletPositionId = w.At("A-01-04").Id, Priority = 1, IsActive = true });
        await w.Db.SaveChangesAsync();

        var result = await w.Allocate(w.A, 120);

        Assert.Equal(["A-01-03", "A-01-04", "A-01-01"], result.Lines.Select(l => l.LocationCode));
        Assert.StartsWith("AOP-preferred range ·", result.Lines[0].Reason);
        Assert.StartsWith("AOP-preferred range (priority 2) ·", result.Lines[2].Reason);
    }

    private static void AddOpenPick(World w, Material material, string code, decimal boxes)
    {
        var pullout = new PulloutTransaction { WarehouseId = 1, ReferenceNumber = $"PO-{code}", IsConfirmed = true, UploadHash = "hash" };
        var line = new PulloutTransactionLine { PulloutTransaction = pullout, MaterialId = material.Id, RequestedQuantityBoxes = boxes };
        line.Picks.Add(new PulloutPick { PalletPositionId = w.At(code).Id, MfgMonth = Pkm, QuantityBoxes = boxes });
        w.Db.PulloutTransactions.Add(pullout);
        w.Db.PulloutTransactionLines.Add(line);
    }

    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 12, 18, 6, 0, 0, TimeSpan.Zero);
        public DateOnly Today => new(2026, 12, 18);
    }
}
