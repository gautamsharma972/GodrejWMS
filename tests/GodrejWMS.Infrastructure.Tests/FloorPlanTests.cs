using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Racks.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>The floor plan: floor areas with a Map row and the non-storage blocks (gangways, free pallet area, cage, office) on one
/// north-to-south grid. A tall block pushes later rows aside; a block that fills the rest of the row spans to the end.</summary>
public class FloorPlanTests
{
    private static Rack FloorArea(string code, int columns, int? mapRow, int? mapOrder, bool floorType = true)
    {
        var area = new Rack
        {
            Code = code, Name = code, Columns = columns, Levels = 1, WarehouseId = 1, MapRow = mapRow, MapOrder = mapOrder,
            ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1
        };
        for (var column = 1; column <= columns; column++)
        {
            area.PalletPositions.Add(new PalletPosition
            {
                Column = column, Level = 1, LocationCode = $"{code}-{column:00}-01", MaxPallets = 3,
                LocationTypeId = floorType ? LocationTypeIds.Floor : LocationTypeIds.Rack, ZoneTypeId = ZoneTypeIds.Fast
            });
        }

        return area;
    }

    private static async Task<AppDbContext> SeedAsync()
    {
        var db = TestDbContextFactory.Create();
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GCPL", Name = "GCPL" });
        db.ZoneTypes.Add(new ZoneType { Id = ZoneTypeIds.Fast, Code = "FAST", DisplayName = "Fast", SortOrder = 1 });
        db.LocationTypes.AddRange(
            new LocationType { Id = LocationTypeIds.Rack, Code = "Rack", DisplayName = "Rack", AutoPutaway = true },
            new LocationType { Id = LocationTypeIds.Floor, Code = "Floor", DisplayName = "Floor", AllowMixedMaterials = true, AllowPkmMixing = true, DefaultMaxPallets = 3 });
        await db.SaveChangesAsync();
        return db;
    }

    private static Task<FloorPlanDto> PlanAsync(AppDbContext db) =>
        new GetFloorPlanHandler(db, new AllWarehouses()).Handle(new GetFloorPlanQuery(1), CancellationToken.None);

    [Fact]
    public async Task NoMapRows_MeansNoPlan_SoThePagesKeepTheirZoneView()
    {
        var db = await SeedAsync();
        db.Racks.Add(FloorArea("F-27", 4, null, null));
        await db.SaveChangesAsync();

        var plan = await PlanAsync(db);

        Assert.False(plan.HasPlan);
        Assert.Empty(plan.PlacedRackIds);
    }

    [Fact]
    public async Task BandsAreDrawnNorthToSouth_WithGangwaysBlocksAndTwoSidesInOrder()
    {
        var db = await SeedAsync();
        db.Racks.AddRange(
            FloorArea("F-27", 30, 3, 1), FloorArea("F-26", 30, 4, 1),
            FloorArea("F-25", 30, 6, 1), FloorArea("F-23", 35, 6, 3), FloorArea("F-24", 30, 7, 1), FloorArea("F-22", 35, 7, 3));
        db.FloorLayoutBlocks.AddRange(
            new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.Cage, Label = "Cage & export", MapRow = 1, MapOrder = 1, Cells = 0 },
            new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.Gangway, Label = "Gangway", MapRow = 2, MapOrder = 1, Cells = 0 },
            new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.FreeArea, Label = "Free pallet area", MapRow = 3, MapOrder = 2, Cells = 0, RowSpan = 2 },
            new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.Gangway, Label = "Gangway", MapRow = 5, MapOrder = 1, Cells = 0 },
            new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.Gangway, Label = "", MapRow = 6, MapOrder = 2, Cells = 2, RowSpan = 2 });
        await db.SaveChangesAsync();

        var plan = await PlanAsync(db);

        Assert.Equal(7, plan.TotalRows);
        Assert.Equal(30 + 2 + 35, plan.TotalCells);
        FloorPlanItemDto At(string label) => plan.Items.Single(i => i.Label == label && i.Kind != "Gangway");

        Assert.Equal(1, plan.Items.Single(i => i.Kind == "Cage").Row);
        Assert.Equal(3, At("F-27").Row);
        Assert.Equal(4, At("F-26").Row);
        // The free pallet area sits to the right of band 1 and is as tall as its two rows.
        var free = plan.Items.Single(i => i.Kind == "FreeArea");
        Assert.Equal((3, 31, 2), (free.Row, free.StartColumn, free.RowSpan));
        // Band 2: the 30-line side on the left, the gangway between the sides, the 35-line side on the right, in both rows.
        Assert.Equal(1, At("F-25").StartColumn);
        Assert.Equal(33, At("F-23").StartColumn);
        Assert.Equal(1, At("F-24").StartColumn);
        Assert.Equal(33, At("F-22").StartColumn);
        Assert.Equal(6, At("F-25").Row);
        Assert.Equal(7, At("F-22").Row);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7 }, plan.Items.Select(i => i.Row).Distinct().Order().ToArray());
        Assert.Equal(new HashSet<int>(plan.Items.Where(i => i.IsArea).Select(i => i.RackId!.Value)), plan.PlacedRackIds);
    }

    [Fact]
    public async Task RacksAndInactiveBlocksAreLeftOutOfThePlan()
    {
        var db = await SeedAsync();
        db.Racks.AddRange(FloorArea("A", 5, 1, 1, floorType: false), FloorArea("F-01", 52, 2, 1));
        db.FloorLayoutBlocks.Add(new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.Office, Label = "Office", MapRow = 2, MapOrder = 2, Cells = 13, IsActive = false });
        await db.SaveChangesAsync();

        var plan = await PlanAsync(db);

        var only = Assert.Single(plan.Items);
        Assert.Equal(("F-01", 52, 1), (only.Label, only.Columns, only.Row));
    }

    private sealed class AllWarehouses : IWarehouseAccessService
    {
        public Task<IReadOnlyList<WarehouseOption>> GetAccessibleWarehousesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WarehouseOption>>([new WarehouseOption(1, "GCPL", "GCPL")]);

        public Task<bool> HasAccessAsync(int warehouseId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
