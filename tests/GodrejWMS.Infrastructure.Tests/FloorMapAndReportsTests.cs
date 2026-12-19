using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Racks.Queries;
using GodrejWMS.Application.Features.Reports.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>
/// Step 5: the Floor Map (grouped by zone, pallets per material, waiting picks counted, empty zones hidden), the Warehouse Heatmap
/// (bands, level filter, column averages, status, activity, stock age) and the reports (location stock pallets, reconciliation no
/// longer flagging shared floor locations, stock against a storage rule, floor pallet size missing).
/// Layout: rack A (2 columns x 2 levels, 1 pallet each, zone Fast) and floor area FL (FL-01-01 in zone Fast, FL-02-01 in zone Reserve,
/// 3 pallets each). Material A: 40 per pallet in racks, 60 on the floor. Material B: 30 everywhere, no floor size set.
/// </summary>
public class FloorMapAndReportsTests
{
    private const int Pkm = 202611;

    private sealed record World(AppDbContext Db, Material A, Material B)
    {
        public PalletPosition At(string code) => Db.PalletPositions.Single(p => p.LocationCode == code);

        public async Task Stock(Material material, string code, decimal boxes, int pkm = Pkm)
        {
            Db.StockBatches.Add(new StockBatch { MaterialId = material.Id, PalletPositionId = At(code).Id, MfgMonth = pkm, QuantityBoxes = boxes });
            await Db.SaveChangesAsync();
        }
    }

    private static async Task<World> SeedAsync()
    {
        var db = TestDbContextFactory.Create();
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GCPL", Name = "GCPL" });
        db.ZoneTypes.AddRange(
            new ZoneType { Id = ZoneTypeIds.Fast, Code = "FAST", DisplayName = "Fast", SortOrder = 1 },
            new ZoneType { Id = ZoneTypeIds.Reserve, Code = "RESERVE", DisplayName = "Reserve", SortOrder = 2 },
            new ZoneType { Id = ZoneTypeIds.Seasonal, Code = "SEASONAL", DisplayName = "Seasonal", SortOrder = 3 });
        db.LocationTypes.AddRange(
            new LocationType { Id = LocationTypeIds.Rack, Code = "Rack", DisplayName = "Rack", AllowPkmMixing = false, AutoPutaway = true },
            new LocationType
            {
                Id = LocationTypeIds.Floor, Code = "Floor", DisplayName = "Floor", AllowMixedMaterials = true, AllowPkmMixing = true, AutoPutaway = true, DefaultMaxPallets = 3
            });

        var rack = new Rack { Code = "A", Name = "A", Columns = 2, Levels = 2, WarehouseId = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var column = 1; column <= 2; column++)
        {
            for (var level = 1; level <= 2; level++)
            {
                rack.PalletPositions.Add(new PalletPosition
                {
                    Column = column, Level = level, LocationCode = $"A-{column:00}-{level:00}", MaxPallets = 1, LocationTypeId = LocationTypeIds.Rack,
                    ZoneTypeId = ZoneTypeIds.Fast
                });
            }
        }

        var floor = new Rack { Code = "FL", Name = "FL", Columns = 2, Levels = 1, WarehouseId = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        floor.PalletPositions.Add(new PalletPosition { Column = 1, Level = 1, LocationCode = "FL-01-01", MaxPallets = 3, LocationTypeId = LocationTypeIds.Floor, ZoneTypeId = ZoneTypeIds.Fast });
        floor.PalletPositions.Add(new PalletPosition { Column = 2, Level = 1, LocationCode = "FL-02-01", MaxPallets = 3, LocationTypeId = LocationTypeIds.Floor, ZoneTypeId = ZoneTypeIds.Reserve });

        var aop = new AopDescription { Code = "SOAP" };
        var a = NewMaterial(60000001, 40, aop);
        var b = NewMaterial(60000002, 30, null);
        db.AddRange(rack, floor, a, b);
        await db.SaveChangesAsync();
        db.StoragePalletSizes.Add(new StoragePalletSize { AopDescriptionId = aop.Id, LocationTypeId = LocationTypeIds.Floor, PalletCapacityBoxes = 60 });
        await db.SaveChangesAsync();
        return new World(db, a, b);
    }

    private static Material NewMaterial(long number, int palletSize, AopDescription? aop) => new()
    {
        MaterialNumber = number, Description = $"M{number}", DesignType = "D", PackSize = 24, GrossWeightKg = 0.5m, LengthMm = 100,
        WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = palletSize, SeasonId = SeasonIds.Rainy, AopDescription = aop
    };

    [Fact]
    public async Task FloorMap_GroupsByZone_CountsPalletsPerMaterial_AndHidesZonesWithoutFloor()
    {
        var w = await SeedAsync();
        await w.Stock(w.A, "FL-01-01", 70); // 2 pallets at 60
        await w.Stock(w.B, "FL-01-01", 20); // 1 pallet at 30
        await w.Stock(w.A, "A-01-01", 40); // rack stock is not on the floor map

        var layout = await new GetFloorLayoutHandler(w.Db, new AllWarehouses()).Handle(new GetFloorLayoutQuery(1), CancellationToken.None);

        Assert.Equal(["Fast", "Reserve"], layout.Zones.Select(z => z.Name)); // Seasonal has no floor locations
        Assert.Equal(2, Assert.Single(layout.Areas).Locations); // one floor area with both locations
        var shared = layout.Zones[0].Locations.Single();
        Assert.Equal("FL-01-01", shared.LocationCode);
        Assert.Equal(3, shared.PalletsUsed);
        Assert.Equal("full", shared.State);
        Assert.Equal([60m, 10m, 20m], shared.Pallets.Select(p => p.Boxes));
        Assert.Equal(shared.Pallets[0].ColorIndex, shared.Pallets[1].ColorIndex);
        Assert.NotEqual(shared.Pallets[0].ColorIndex, shared.Pallets[2].ColorIndex);
        Assert.Equal("empty", layout.Zones[1].Locations.Single().State);
        Assert.Equal(3, layout.Zones[0].PalletsUsed);
        Assert.Equal(3, layout.Zones[0].PalletsTotal);
    }

    [Fact]
    public async Task FloorMap_BoxesWaitingToBePicked_TakeAPallet_AndShowAsGitOut()
    {
        var w = await SeedAsync();
        await w.Stock(w.B, "FL-02-01", 30);
        AddOpenPick(w, w.B, "FL-02-01", 30, "PO-77");
        await w.Db.SaveChangesAsync();

        var layout = await new GetFloorLayoutHandler(w.Db, new AllWarehouses()).Handle(new GetFloorLayoutQuery(1), CancellationToken.None);

        var location = layout.Zones.Single(z => z.Name == "Reserve").Locations.Single();
        Assert.Equal(2, location.PalletsUsed);
        Assert.Equal(["PO-77"], location.GitOutReferences);
        Assert.Contains(location.Items, i => i.Kind == "GIT-OUT");
    }

    [Fact]
    public async Task Heatmap_Fill_BandsRacksAndFloor_AndAveragesColumnsForAllLevels()
    {
        var w = await SeedAsync();
        await w.Stock(w.A, "A-01-01", 40); // 100%
        await w.Stock(w.A, "A-01-02", 10); // 25%
        await w.Stock(w.B, "FL-01-01", 30); // 1 of 3 pallets

        var all = await Heatmap(w, HeatmapBasis.Fill);
        var groundOnly = await Heatmap(w, HeatmapBasis.Fill, level: 2);

        Assert.Equal(5, all.Cells.Single(c => c.LocationCode == "A-01-01").Band);
        Assert.Equal(2, all.Cells.Single(c => c.LocationCode == "A-01-02").Band);
        Assert.Equal(2, all.Cells.Single(c => c.LocationCode == "FL-01-01").Band); // 33%
        Assert.Equal(0, all.Cells.Single(c => c.LocationCode == "A-02-01").Band);
        var column = all.Columns.Single(c => c.Column == 1);
        Assert.Equal(62.5m, column.Value);
        Assert.Equal(4, column.Band);
        Assert.Equal(["A-01-02", "A-02-02"], groundOnly.Cells.Select(c => c.LocationCode).Order());
        Assert.Equal(6, all.TotalLocations); // 4 rack + 2 floor locations
        Assert.Equal(["A", "FL"], all.Racks.Select(r => r.Code)); // one entry per rack, not one per location
        Assert.Equal(5, all.FreeFloorPallets);
    }

    [Fact]
    public async Task Heatmap_Status_ActivityAndAge()
    {
        var w = await SeedAsync();
        await w.Stock(w.A, "A-01-01", 10, pkm: 202512); // 12 months old on 2026-12
        await w.Stock(w.B, "A-02-01", 10);
        AddOpenPick(w, w.B, "A-02-01", 5, "PO-1");
        var picked = AddOpenPick(w, w.A, "A-01-01", 5, "PO-2");
        picked.PickedAt = TestServices.Now.AddDays(-1);
        await w.Db.SaveChangesAsync();

        var status = await Heatmap(w, HeatmapBasis.Status);
        var picks = await Heatmap(w, HeatmapBasis.PickActivity, days: 7);
        var age = await Heatmap(w, HeatmapBasis.StockAge);

        Assert.Equal(4, status.Cells.Single(c => c.LocationCode == "A-02-01").Band); // GIT-OUT
        Assert.Equal(1, status.Cells.Single(c => c.LocationCode == "A-01-01").Band); // in stock
        Assert.Equal(1, picks.Cells.Single(c => c.LocationCode == "A-01-01").Value);
        Assert.Equal(5, picks.Cells.Single(c => c.LocationCode == "A-01-01").Band);
        Assert.Equal(0, picks.Cells.Single(c => c.LocationCode == "A-02-01").Band);
        Assert.Equal(11, age.Cells.Single(c => c.LocationCode == "A-01-01").Value); // Dec 2025 -> Nov 2026 (test clock)
        Assert.Equal(4, age.Cells.Single(c => c.LocationCode == "A-01-01").Band);
    }

    [Fact]
    public async Task LocationStockReport_ShowsFloorPallets_AndFiltersByType()
    {
        var w = await SeedAsync();
        await w.Stock(w.A, "FL-01-01", 70);
        await w.Stock(w.B, "FL-01-01", 20);

        var floorOnly = await new GetLocationStockReportHandler(w.Db, new AllWarehouses(), new AllowAllPermissions())
            .Handle(new GetLocationStockReportQuery(new LocationStockReportFilter(1, LocationTypeId: LocationTypeIds.Floor)), CancellationToken.None);

        Assert.All(floorOnly, r => Assert.Equal("Floor", r.LocationType));
        var shared = floorOnly.Where(r => r.LocationCode == "FL-01-01").ToList();
        Assert.All(shared, r => Assert.Equal(3, r.PalletsUsed));
        Assert.All(shared, r => Assert.Equal(150, r.Capacity)); // 2 x 60 + 1 x 30, no free pallet
        Assert.DoesNotContain(floorOnly, r => r.LocationCode.StartsWith("A-"));
    }

    [Fact]
    public async Task Reconciliation_LeavesSharedFloorAlone_FlagsRacks_RulesAndMissingFloorSizes()
    {
        var w = await SeedAsync();
        await w.Stock(w.A, "FL-01-01", 30);
        await w.Stock(w.B, "FL-01-01", 30);
        await w.Stock(w.A, "A-01-01", 10);
        await w.Stock(w.B, "A-01-01", 10);
        w.A.MaxRackLevel = 1;
        await w.Db.SaveChangesAsync();
        await w.Stock(w.A, "A-02-02", 5); // above Ground for an "up to Ground" material

        var report = await new GetStockReconciliationReportHandler(w.Db, new AllowAllPermissions(), new AllWarehouses())
            .Handle(new GetStockReconciliationReportQuery(1), CancellationToken.None);

        var mixed = report.Issues.Where(i => i.Check == ReconciliationChecks.MixedLocation).Select(i => i.Location).ToList();
        Assert.Equal(["A-01-01"], mixed);
        Assert.Contains(report.Issues, i => i.Check == ReconciliationChecks.AgainstStorageRule && i.Location == "A-02-02");
        var missing = Assert.Single(report.Issues, i => i.Check == ReconciliationChecks.FloorSizeMissing);
        Assert.Equal(60000002, missing.MaterialNumber); // B has no floor size; A has one through its AOP Code
    }

    private static Task<WarehouseHeatmapDto> Heatmap(World w, HeatmapBasis basis, int? level = null, int days = 30) =>
        new GetWarehouseHeatmapHandler(w.Db, new AllWarehouses(), new SvcClock()).Handle(new GetWarehouseHeatmapQuery(1, basis, level, days), CancellationToken.None);

    private static PulloutPick AddOpenPick(World w, Material material, string code, decimal boxes, string reference)
    {
        var pullout = new PulloutTransaction { WarehouseId = 1, ReferenceNumber = reference, IsConfirmed = true, UploadHash = "hash-" + reference };
        var line = new PulloutTransactionLine { PulloutTransaction = pullout, MaterialId = material.Id, RequestedQuantityBoxes = boxes };
        var pick = new PulloutPick { PalletPositionId = w.At(code).Id, MfgMonth = Pkm, QuantityBoxes = boxes };
        line.Picks.Add(pick);
        w.Db.PulloutTransactions.Add(pullout);
        w.Db.PulloutTransactionLines.Add(line);
        return pick;
    }

    private sealed class AllWarehouses : IWarehouseAccessService
    {
        public Task<IReadOnlyList<WarehouseOption>> GetAccessibleWarehousesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WarehouseOption>>([new WarehouseOption(1, "GCPL", "GCPL")]);

        public Task<bool> HasAccessAsync(int warehouseId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
