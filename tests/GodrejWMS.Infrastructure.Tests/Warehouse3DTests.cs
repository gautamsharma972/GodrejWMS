using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Racks;
using GodrejWMS.Application.Features.Racks.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>
/// The Warehouse 3D model: the same layout as the Warehouse Heatmap (floor plan north part, rack rows Q..A with an aisle in front of
/// each, F-01 and the office at the south end; racks of one name run on column after column with the one cross gangway after column
/// 27), and each location's contents grouped by material + PKM with the same fill, age and status bands as the heatmap.
/// Layout: cage (plan row 1), floor area F01 (plan row 2, 3 locations) beside the office; racks A (2 columns x 2 levels) and A1
/// (2 columns x 3 levels) under rack name A; rack B (2 columns x 2 levels).
/// </summary>
public class Warehouse3DTests
{
    private const int Nov = 202611, Dec = 202612;

    private sealed record World(AppDbContext Db, Material A, Material B)
    {
        public PalletPosition At(string code) => Db.PalletPositions.Single(p => p.LocationCode == code);

        public async Task Stock(Material material, string code, decimal boxes, int pkm)
        {
            Db.StockBatches.Add(new StockBatch { MaterialId = material.Id, PalletPositionId = At(code).Id, MfgMonth = pkm, QuantityBoxes = boxes });
            await Db.SaveChangesAsync();
        }
    }

    private static Rack NewRack(string code, string name, int columns, int levels, int fromColumn = 1, bool floor = false, int? mapRow = null, int? type = null, int? pallets = null)
    {
        var rack = new Rack
        {
            Code = code, Name = name, Columns = columns, Levels = levels, FromColumn = fromColumn, WarehouseId = 1, MapRow = mapRow, MapOrder = mapRow is null ? null : 1,
            ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1,
            // As at RWH-PURNA: floor rows F01 to F13 are crossed by the gangway after their 30th location.
            MapGangwayAfter = floor && System.Text.RegularExpressions.Regex.IsMatch(code, "^F(0[1-9]|1[0-3])$") ? 30 : null
        };
        for (var column = fromColumn; column < fromColumn + columns; column++)
        {
            for (var level = 1; level <= levels; level++)
            {
                rack.PalletPositions.Add(new PalletPosition
                {
                    Column = column, Level = level, LocationCode = $"{code}-{column:00}-{level:00}", MaxPallets = pallets ?? (floor ? 3 : 1),
                    LocationTypeId = type ?? (floor ? LocationTypeIds.Floor : LocationTypeIds.Rack), ZoneTypeId = ZoneTypeIds.Fast
                });
            }
        }

        return rack;
    }

    private static Task<World> SeedAsync(params Rack[] extra) => SeedAsync(3, extra);

    private static async Task<World> SeedAsync(int f01Columns, params Rack[] extra)
    {
        var db = TestDbContextFactory.Create();
        // The warehouse's layout as at RWH-PURNA (scripts/sql/20261226_RwhPurnaLayoutData.sql): cross gangway after rack column 27,
        // 2 cells wide; the south section under F01.
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GCPL", Name = "GCPL", MapGangwayAfterColumn = 27, MapGangwayCells = 2, MapAnnexBelowArea = "F01" });
        db.ZoneTypes.Add(new ZoneType { Id = ZoneTypeIds.Fast, Code = "FAST", DisplayName = "Fast", SortOrder = 1 });
        db.LocationTypes.AddRange(
            new LocationType { Id = LocationTypeIds.Rack, Code = "Rack", DisplayName = "Rack", AutoPutaway = true },
            new LocationType { Id = LocationTypeIds.Floor, Code = "Floor", DisplayName = "Floor", AllowMixedMaterials = true, AllowPkmMixing = true, DefaultMaxPallets = 3 },
            new LocationType { Id = LocationTypeIds.Cage, Code = "Cage", DisplayName = "Cage", AllowMixedMaterials = true, AllowPkmMixing = true });
        db.Racks.AddRange(NewRack("A", "A", 2, 2), NewRack("A1", "A", 2, 3, fromColumn: 3), NewRack("B", "B", 2, 2), NewRack("F01", "F01", f01Columns, 1, floor: true, mapRow: 2));
        db.Racks.AddRange(extra);
        db.FloorLayoutBlocks.AddRange(
            new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.Cage, Label = "Cage & export", MapRow = 1, MapOrder = 1, Cells = 0 },
            new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.Office, Label = "Office", MapRow = 2, MapOrder = 2, Cells = 4 });
        db.FloorLayoutBlocks.AddRange(SouthOfF01(1));
        db.WarehouseEquipment.AddRange(
            new WarehouseEquipment { WarehouseId = 1, Name = "Reach Truck", Model = "reach", SortOrder = 1 },
            new WarehouseEquipment { WarehouseId = 1, Name = "Electric Pallet Truck", Model = "walkie", SortOrder = 2 },
            new WarehouseEquipment { WarehouseId = 1, Name = "Rider Pallet Truck", Model = "rider", SortOrder = 3 },
            new WarehouseEquipment { WarehouseId = 1, Name = "Hand Pallet Truck", Model = "hand", SortOrder = 4 });
        var a = NewMaterial(60000001, 40);
        var b = NewMaterial(60000002, 30);
        db.AddRange(a, b);
        await db.SaveChangesAsync();
        return new World(db, a, b);
    }

    /// <summary>RWH-PURNA's south section, as in scripts/sql/20261226_RwhPurnaLayoutData.sql.</summary>
    private static FloorLayoutBlock[] SouthOfF01(int warehouseId)
    {
        FloorLayoutBlock B(FloorLayoutBlockKind kind, string label, int row, int order, int start, int cells, int rows = 1, string? holds = null, bool vertical = false) =>
            new() { WarehouseId = warehouseId, Section = FloorLayoutSection.Annex, Kind = kind, Label = label, MapRow = row, MapOrder = order, StartColumn = start,
                    Cells = cells, RowSpan = rows, HoldsRackCodes = holds, Vertical = vertical };
        return
        [
            B(FloorLayoutBlockKind.Gangway, "Gangway", 1, 1, 1, 0),
            B(FloorLayoutBlockKind.Exit, "Emergency Exit", 2, 1, 48, 1),
            B(FloorLayoutBlockKind.Cage, "Aerosol Cage Area", 3, 1, 19, 13, 3, "ACB1,ACB2,ACB3", true),
            B(FloorLayoutBlockKind.Gangway, "Gangway", 3, 2, 16, 3, 3),
            B(FloorLayoutBlockKind.Cage, "Aerosol Cage Area", 3, 3, 13, 3, 3, "ACS1,ACS2", true),
            B(FloorLayoutBlockKind.Charging, "Reach Truck & Fork Lift Charging Area", 3, 4, 7, 6, 3),
            B(FloorLayoutBlockKind.Canteen, "Men Canteen", 3, 5, 3, 4, 3),
            B(FloorLayoutBlockKind.Office, "Floor Office", 3, 6, 0, 3),
            B(FloorLayoutBlockKind.Canteen, "Women Canteen", 4, 1, 0, 3),
            B(FloorLayoutBlockKind.Washroom, "Washroom Area", 5, 1, -1, 4),
            B(FloorLayoutBlockKind.Exit, "Emergency Exit", 6, 1, 16, 3),
        ];
    }

    private static Material NewMaterial(long number, int palletSize) => new()
    {
        MaterialNumber = number, Description = $"Material {number}", DesignType = "D", PackSize = 24, GrossWeightKg = 0.5m, LengthMm = 100,
        WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = palletSize, SeasonId = SeasonIds.Rainy
    };

    private static Task<Warehouse3DDto> ModelAsync(World w) =>
        new GetWarehouse3DHandler(w.Db, new AllWarehouses(), new SvcClock()).Handle(new GetWarehouse3DQuery(1), CancellationToken.None);

    [Fact]
    public async Task TheBuildingRunsNorthToSouth_LikeTheHeatmap()
    {
        var w = await SeedAsync();

        var model = await ModelAsync(w);

        // Cage (north), aisle, rack row B, aisle, rack row A (A + A1), aisle, then F01 beside the office.
        // (South of F01 follows the fixed south end of the building: see SouthOfF01_TheBuildingEnds_...)
        Assert.Equal(new[] { "block", "aisle", "rack", "aisle", "rack", "aisle", "floor" }, model.Rows.Take(7).Select(r => r.K).ToArray());
        Assert.Equal("B", model.Rows[2].L);
        Assert.Equal("A, A1", model.Rows[4].L);
        Assert.Equal(6, model.Blocks.Single(b => b.K == "Office" && b.L == "Office").R);
        Assert.Equal(0, model.Blocks.Single(b => b.K == "Cage" && b.L == "Cage & export").R);
        // Rack name A runs on: A in cells 1-2, A1 in cells 3-4, at the rack's own levels.
        var a1 = model.Strips.Single(s => s.C == "A1");
        Assert.Equal((4, 3, 4, 3, false), (a1.R, a1.X0, a1.X1, a1.Lv, a1.F));
        Assert.Equal((3, 2), (model.Locations.Single(l => l.C == "A1-03-02").X, model.Locations.Single(l => l.C == "A1-03-02").Lv));
        Assert.Equal(6, model.Locations.Single(l => l.C == "F01-02-01").R);
        Assert.True(model.Locations.Single(l => l.C == "F01-02-01").F);
        Assert.Equal(3, model.MaxLevel);
        Assert.Equal(4 + 6 + 4 + 3, model.Locations.Count);
    }

    [Fact]
    public async Task TheCrossGangway_SplitsLongRackRowsAfterColumn27()
    {
        var w = await SeedAsync(NewRack("C", "C", 30, 1));

        var model = await ModelAsync(w);

        Assert.Equal(27, model.Locations.Single(l => l.C == "C-27-01").X);
        Assert.Equal(27 + 1 + 2, model.Locations.Single(l => l.C == "C-28-01").X);
        Assert.Equal((27, 2), (model.GangwayAfter, model.GangwayCells));
    }

    [Fact]
    public async Task F01_Has30LocationsBeforeTheGangway_And23After_EachSideAsWideAsTheRacksBesideIt()
    {
        // Rack row A (A, A1 and A2): 51 columns, so 27 before the gangway and 24 after (cells 30 to 53). F01: 53 floor locations.
        var w = await SeedAsync(53, NewRack("A2", "A", 47, 1, fromColumn: 5));

        var model = await ModelAsync(w);
        var plan = await new GetFloorPlanHandler(w.Db, new AllWarehouses()).Handle(new GetFloorPlanQuery(1), CancellationToken.None);
        double X(string code) => model.Locations.Single(l => l.C == code).X;
        double? Wd(string code) => model.Locations.Single(l => l.C == code).Wd;

        Assert.Equal(30, plan.Items.Single(i => i.Label == "F01").GangwayAfter);
        // Left: 30 locations across rack cells 1-27 (0.9 of a rack column each); right: 23 across cells 30-53 (24/23 each).
        Assert.Equal(0.9, Wd("F01-01-01")!.Value, 4);
        Assert.Equal(0.95, X("F01-01-01"), 4);
        Assert.Equal(27.05, X("F01-30-01"), 4);
        Assert.Equal(24.0 / 23, Wd("F01-31-01")!.Value, 4);
        Assert.Equal(29.5 + 12.0 / 23, X("F01-31-01"), 4);
        Assert.Equal(53.5 - 12.0 / 23, X("F01-53-01"), 4);
        // Nothing of F01 stands in the gangway cells (28, 29), and the rack beside it keeps whole columns.
        Assert.DoesNotContain(model.Locations, l => l.F && l.X > 27.5 && l.X < 29.5);
        Assert.Null(Wd("A2-28-01"));
        Assert.Equal(30, X("A2-28-01"));
    }

    [Fact]
    public async Task F02_NorthOfTheRacks_Has30LocationsBeforeTheGangway_AlongTheNorthernRackRow()
    {
        // Northern rack row B (B, B2): 62 columns, so 35 after the gangway (cells 30 to 64). F02: 65 floor locations, north of everything.
        var w = await SeedAsync(3, NewRack("B2", "B", 60, 1, fromColumn: 3), NewRack("F02", "F02", 65, 1, floor: true, mapRow: 0));

        var model = await ModelAsync(w);
        var plan = await new GetFloorPlanHandler(w.Db, new AllWarehouses()).Handle(new GetFloorPlanQuery(1), CancellationToken.None);
        var f02 = model.Locations.Where(l => l.C.StartsWith("F02-")).ToDictionary(l => l.C);

        Assert.Equal(30, plan.Items.Single(i => i.Label == "F02").GangwayAfter);
        Assert.Equal(0, f02["F02-01-01"].R);
        Assert.Equal(27.05, f02["F02-30-01"].X, 4);
        // 35 locations beside the 35 rack columns after the gangway: one rack column each, in line with B2-28 (cell 30).
        Assert.Equal(30, f02["F02-31-01"].X, 4);
        Assert.Equal(model.Locations.Single(l => l.C == "B2-28-01").X, f02["F02-31-01"].X, 4);
        Assert.Equal(64, f02["F02-65-01"].X, 4);
        Assert.DoesNotContain(f02.Values, l => l.X > 27.5 && l.X < 29.5);
    }

    [Fact]
    public async Task TheCrossGangway_CrossesOnlyFloorRowsThatHaveAGangwayPosition()
    {
        // F14 has no gangway position (Rack.MapGangwayAfter), so it is not crossed even though it is long.
        var w = await SeedAsync(3, NewRack("F14", "F14", 40, 1, floor: true, mapRow: 0), NewRack("F13", "F13", 40, 1, floor: true, mapRow: -1));

        var plan = await new GetFloorPlanHandler(w.Db, new AllWarehouses()).Handle(new GetFloorPlanQuery(1), CancellationToken.None);

        Assert.Equal(30, plan.Items.Single(i => i.Label == "F13").GangwayAfter);
        Assert.Equal(0, plan.Items.Single(i => i.Label == "F14").GangwayAfter);
        Assert.Equal(40, plan.Items.Single(i => i.Label == "F14").Cells);
    }

    [Fact]
    public async Task AnEmergencyExitInTheWestWall_StandsInTheStagingStrip_BesideItsRow()
    {
        // As at RWH-PURNA: an exit at the loading bay exactly in front of F02-01 (F02's row, StartColumn -1, both halves of the strip).
        var w = await SeedAsync(3, NewRack("F02", "F02", 65, 1, floor: true, mapRow: 0));
        w.Db.FloorLayoutBlocks.Add(new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.Exit, Label = "Emergency Exit", MapRow = 0, StartColumn = -1, Cells = 2 });
        await w.Db.SaveChangesAsync();

        var plan = await new GetFloorPlanHandler(w.Db, new AllWarehouses()).Handle(new GetFloorPlanQuery(1), CancellationToken.None);
        var model = await ModelAsync(w);

        var f02 = plan.Items.Single(i => i.Label == "F02");
        var exit = plan.Items.Single(i => i.Kind == "Exit");
        Assert.Equal((f02.Row, -1, 2), (exit.Row, exit.StartColumn, exit.Cells));
        Assert.Equal(1, f02.StartColumn);                                             // F02 still starts at the west end of its row
        var staging = 4.0 / 1.35;
        var block = model.Blocks.Single(b => b.K == "Exit" && b.X < 1);
        Assert.Equal(model.Locations.Single(l => l.C == "F02-01-01").R, block.R);
        Assert.Equal((1 - staging, staging), (block.X, block.W), new RoundedPair());
    }

    [Fact]
    public async Task AStripLabel_StandsOnTheWestStrip_BesideTheRackRowsItNames()
    {
        // As at RWH-PURNA: "Staging · loading / unloading" in front of racks I and J; here in front of rack rows A and B.
        var w = await SeedAsync();
        w.Db.FloorLayoutBlocks.Add(new FloorLayoutBlock { WarehouseId = 1, Kind = FloorLayoutBlockKind.StripLabel, Label = "Staging · loading / unloading", StartColumn = -1, Cells = 2, HoldsRackCodes = "A,B" });
        await w.Db.SaveChangesAsync();

        var plan = await new GetFloorPlanHandler(w.Db, new AllWarehouses()).Handle(new GetFloorPlanQuery(1), CancellationToken.None);
        var model = await ModelAsync(w);

        Assert.Equal(new[] { "A", "B" }, plan.StripLabels.Single().HoldsCodes);
        Assert.DoesNotContain(plan.Items, i => i.Kind == "StripLabel");                    // takes no plan row
        var label = model.Blocks.Single(b => b.K == "StripLabel");
        Assert.Equal((2, 3), (label.R, label.Rs));                                          // rack row B (2) to rack row A (4)
        Assert.True(label.X + label.W <= 1.001);                                            // on the west strip
    }

    [Fact]
    public async Task AnotherWarehouse_GetsOnlyItsOwnLayout_NothingOfRwhPurna()
    {
        // Warehouse 2 has its own F01, racks and a layout block, but no gangway, no south section and no equipment of its own.
        var w = await SeedAsync(53, NewRack("A2", "A", 47, 1, fromColumn: 5));
        w.Db.Warehouses.Add(new Warehouse { Id = 2, Code = "WH2", Name = "Second warehouse" });
        var other = new[] { NewRack("A", "A", 40, 1), NewRack("F01", "F01", 53, 1, floor: true, mapRow: 2) };
        foreach (var rack in other) rack.WarehouseId = 2;
        w.Db.Racks.AddRange(other);
        w.Db.FloorLayoutBlocks.Add(new FloorLayoutBlock { WarehouseId = 2, Kind = FloorLayoutBlockKind.Office, Label = "Office 2", MapRow = 2, MapOrder = 2, Cells = 4 });
        await w.Db.SaveChangesAsync();

        var plan = await new GetFloorPlanHandler(w.Db, new AllWarehouses()).Handle(new GetFloorPlanQuery(2), CancellationToken.None);
        var model = await new GetWarehouse3DHandler(w.Db, new AllWarehouses(), new SvcClock()).Handle(new GetWarehouse3DQuery(2), CancellationToken.None);

        Assert.Equal(("Second warehouse", "WH2"), (model.WarehouseName, model.WarehouseCode));   // shown as "Second warehouse (WH2)"
        Assert.Null(plan.Annex);
        Assert.False(plan.HasGangway);
        Assert.Equal(0, plan.Items.Single(i => i.Label == "F01").GangwayAfter);
        Assert.Equal((0, 0), (model.GangwayAfter, model.GangwayCells));
        Assert.Equal(40, model.Locations.Single(l => l.C == "A-40-01").X);                 // racks run on without a gangway
        Assert.Equal(new[] { "Office 2" }, model.Blocks.Select(b => b.L).ToArray());
        Assert.Empty(model.Equipment!);
        Assert.DoesNotContain(model.Locations, l => l.Rk is var rk && w.Db.Racks.Single(r => r.Id == rk).WarehouseId != 2);

        // And RWH-PURNA keeps all of its own.
        var purna = await ModelAsync(w);
        Assert.Equal(11, purna.Blocks.Count(b => b.R > purna.Locations.Single(l => l.C == "F01-01-01").R));
        Assert.Equal(new[] { "Reach Truck", "Electric Pallet Truck", "Rider Pallet Truck", "Hand Pallet Truck" }, purna.Equipment!.Select(e => e.N).ToArray());
        Assert.Equal(new[] { "reach", "walkie", "rider", "hand" }, purna.Equipment!.Select(e => e.M).ToArray());
    }

    [Fact]
    public async Task SouthOfF01_TheBuildingEnds_WithGangwayExitsCagesChargingCanteensAndWashroom_UnderF01sLocations()
    {
        // Rack row A (A, A1, A2): 51 columns, so F01 (53 locations) has 30 before the gangway (0.9 cell each) and 23 after (24/23 each).
        var w = await SeedAsync(53, NewRack("A2", "A", 47, 1, fromColumn: 5));

        var model = await ModelAsync(w);
        var plan = await new GetFloorPlanHandler(w.Db, new AllWarehouses()).Handle(new GetFloorPlanQuery(1), CancellationToken.None);

        Assert.Equal(11, plan.Annex!.Count);
        Assert.Equal(6, plan.AnnexRows);
        // After F01's row: gangway, exit edge, three rows of rooms and areas, the south wall's exit edge.
        var f01Row = model.Locations.Single(l => l.C == "F01-01-01").R;
        Assert.Equal(new[] { "gangway", "edge", "block", "block", "block", "edge" }, model.Rows.Skip(f01Row + 1).Select(r => r.K).ToArray());
        W3dBlockDto Block(string kind, string label, int f01Column) =>
            model.Blocks.Single(b => b.K == kind && b.L == label && b.R > f01Row && Math.Abs(b.X - (f01Column <= 30 ? 1 + (f01Column - 1) * 0.9 : 30 + (f01Column - 31) * 24.0 / 23)) < 0.001);
        // Blocks sit under the F01 locations they are drawn against (F01-48: left edge at cell 47.5 - 12/23 - 24/23 * 5 ...).
        var f01Left48 = model.Locations.Single(l => l.C == "F01-48-01").X - 12.0 / 23 + 0.5;
        Assert.Equal(f01Left48, Block("Exit", "Emergency Exit", 48).X, 0.002);                    // just below the gangway, opposite F01-48
        Assert.Equal(f01Row + 2, Block("Exit", "Emergency Exit", 48).R);
        // The big aerosol cage runs from F01-19 to F01-31 and ends exactly where F01-31 ends; nothing of the annex runs further east
        // than F01-31 except the full-width gangway and the exit opposite F01-48.
        var bigCage = Block("Cage", "Aerosol Cage Area", 19);
        var f01_31 = model.Locations.Single(l => l.C == "F01-31-01");
        Assert.Equal(f01_31.X + f01_31.Wd!.Value / 2 + 0.5, bigCage.X + bigCage.W, 0.002);
        Assert.True(bigCage.H);
        Assert.Equal((3, f01Row + 3), (bigCage.Rs, bigCage.R));
        Assert.Equal(2.7, Block("Gangway", "Gangway", 16).W, 0.002);                              // F01-16 to F01-18
        Assert.Equal(f01Row + 6, Block("Exit", "Emergency Exit", 16).R);                      // at that gangway's far end
        Assert.Equal(2.7, Block("Cage", "Aerosol Cage Area", 13).W, 0.002);                       // small cage, F01-13 to F01-15
        Assert.Equal(5.4, Block("Charging", "Reach Truck & Fork Lift Charging Area", 7).W, 0.002);
        Assert.Equal(3.6, Block("Canteen", "Men Canteen", 3).W, 0.002);
        // Floor office over women canteen from the middle of the west staging strip to F01-2; the washroom from the building's west edge.
        var staging = 4.0 / 1.35;
        W3dBlockDto Room(string label) => model.Blocks.Single(b => b.L == label && b.R > f01Row);
        Assert.Equal((f01Row + 3, 1 - staging / 2, staging / 2 + 1.8), (Room("Floor Office").R, Room("Floor Office").X, Room("Floor Office").W), new RoundedRoom());
        Assert.Equal((f01Row + 4, 1 - staging / 2, staging / 2 + 1.8), (Room("Women Canteen").R, Room("Women Canteen").X, Room("Women Canteen").W), new RoundedRoom());
        Assert.Equal((f01Row + 5, 1 - staging, staging + 1.8), (Room("Washroom Area").R, Room("Washroom Area").X, Room("Washroom Area").W), new RoundedRoom());
        Assert.All(model.Blocks.Where(b => b.R > f01Row && b.K != "Gangway" && b.K != "Exit"), b => Assert.True(b.X + b.W <= bigCage.X + bigCage.W + 0.001));
        // No cage rows set up: the cages are drawn empty and nothing else changes.
        Assert.DoesNotContain(plan.Annex, i => i.Inner is { Count: > 0 });
        Assert.DoesNotContain(model.Locations, l => l.Zf is not null);
    }

    [Fact]
    public async Task AerosolCages_HoldTheirCageRows_WithAGangwayBetweenRows()
    {
        // Big cage: ACB1-ACB3, 10 locations of 4 pallets each; small cage: ACS1-ACS2, 10 locations of 2 pallets each (location type Cage).
        var cages = new[] { "ACB1", "ACB2", "ACB3", "ACS1", "ACS2" }
            .Select(code => NewRack(code, code[..3], 10, 1, type: LocationTypeIds.Cage, pallets: code.StartsWith("ACB") ? 4 : 2)).ToArray();
        var w = await SeedAsync(53, [NewRack("A2", "A", 47, 1, fromColumn: 5), .. cages]);

        var model = await ModelAsync(w);
        var plan = await new GetFloorPlanHandler(w.Db, new AllWarehouses()).Handle(new GetFloorPlanQuery(1), CancellationToken.None);
        var heatmap = await new GetWarehouseHeatmapHandler(w.Db, new AllWarehouses(), new SvcClock()).Handle(new GetWarehouseHeatmapQuery(1), CancellationToken.None);
        W3dLocationDto L(string code) => model.Locations.Single(l => l.C == code);

        // The cage rows are placed in the annex (not listed as loose floor areas, not drawn as rack rows).
        var big = plan.Annex!.Single(i => i.HoldsCodes?.Contains("ACB1") == true);
        Assert.Equal(new[] { "ACB1", "ACB2", "ACB3" }, big.Inner!.Select(r => r.Label).ToArray());
        Assert.Equal(new[] { "ACS1", "ACS2" }, plan.Annex!.Single(i => i.HoldsCodes?.Contains("ACS1") == true).Inner!.Select(r => r.Label).ToArray());
        Assert.All(cages, c => Assert.Contains(c.Id, plan.PlacedRackIds));
        Assert.DoesNotContain(model.Rows, r => r.K == "floor" && r.L.StartsWith("AC"));
        Assert.All(heatmap.Racks.Where(r => r.Code.StartsWith("AC")), r => Assert.True(r.IsFloor));
        Assert.Equal(50, model.Locations.Count(l => l.Zf is not null));
        Assert.Equal(160, model.Locations.Where(l => l.Zf is not null).Sum(l => l.Mp));

        // Big cage: three rows side by side running north-south, each 1/4.1 of the block wide, a gangway 0.55 of that between them;
        // 10 locations down each row. The block still ends with F01-31.
        var bigBlock = model.Blocks.Single(b => b.K == "Cage" && b.H && b.W > 5);
        Assert.True(big.Vertical);
        var share = 1 / 4.1;
        Assert.Equal(bigBlock.X - 0.5 + share / 2 * bigBlock.W, L("ACB1-01-01").X, 3);
        Assert.Equal(bigBlock.X - 0.5 + (1.55 * share + share / 2) * bigBlock.W, L("ACB2-05-01").X, 3);
        Assert.Equal(bigBlock.X - 0.5 + (1 - share / 2) * bigBlock.W, L("ACB3-10-01").X, 3);
        Assert.Equal(share * bigBlock.W, L("ACB1-01-01").Wd!.Value, 3);
        Assert.Equal((0.0, 0.1), (L("ACB1-01-01").Zf!.Value, L("ACB1-01-01").Df!.Value), new RoundedPair());
        Assert.Equal(0.9, L("ACB3-10-01").Zf!.Value, 3);
        Assert.All(model.Locations.Where(l => l.C.StartsWith("ACB")), l => Assert.Equal((bigBlock.R, 3), (l.R, l.Rs!.Value)));

        // Small cage: two rows side by side (north-south), a gangway between; 10 locations down each row.
        var smallBlock = model.Blocks.Single(b => b.K == "Cage" && b.H && b.W < 5);
        var narrow = 1 / 2.55;
        Assert.Equal(smallBlock.X - 0.5 + narrow / 2 * smallBlock.W, L("ACS1-01-01").X, 0.002);
        Assert.Equal(smallBlock.X - 0.5 + (1.55 * narrow + narrow / 2) * smallBlock.W, L("ACS2-01-01").X, 0.002);
        Assert.Equal((0.0, 0.1), (L("ACS1-01-01").Zf!.Value, L("ACS1-01-01").Df!.Value), new RoundedPair());
        Assert.Equal(0.9, L("ACS2-10-01").Zf!.Value, 0.002);
        Assert.Equal(narrow * smallBlock.W, L("ACS1-01-01").Wd!.Value, 0.002);
    }

    private sealed class RoundedRoom : IEqualityComparer<(int, double, double)>
    {
        public bool Equals((int, double, double) x, (int, double, double) y) => x.Item1 == y.Item1 && Math.Abs(x.Item2 - y.Item2) < 0.002 && Math.Abs(x.Item3 - y.Item3) < 0.002;
        public int GetHashCode((int, double, double) obj) => obj.Item1;
    }

    private sealed class RoundedPair : IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double) x, (double, double) y) => Math.Abs(x.Item1 - y.Item1) < 0.001 && Math.Abs(x.Item2 - y.Item2) < 0.001;
        public int GetHashCode((double, double) obj) => 0;
    }

    [Fact]
    public async Task EachMaterialAndPkm_IsItsOwnCartonBlock_WithTheHeatmapsBands()
    {
        var w = await SeedAsync();
        await w.Stock(w.A, "F01-01-01", 50, Nov);
        await w.Stock(w.A, "F01-01-01", 10, Dec);
        await w.Stock(w.B, "F01-01-01", 12, Nov);
        await w.Stock(w.A, "A-01-02", 20, Nov);

        var model = await ModelAsync(w);
        var heatmap = await new GetWarehouseHeatmapHandler(w.Db, new AllWarehouses(), new SvcClock())
            .Handle(new GetWarehouseHeatmapQuery(1), CancellationToken.None);

        var floor = model.Locations.Single(l => l.C == "F01-01-01");
        Assert.NotNull(floor.It);
        Assert.Equal(
            new[] { (60000001L, "NOV|2026", 50m, "S"), (60000001L, "DEC|2026", 10m, "S"), (60000002L, "NOV|2026", 12m, "S") },
            floor.It!.Select(i => (i.M, i.P, i.B, i.K)).ToArray());
        Assert.Equal("Material 60000001", floor.It![0].D);
        Assert.Equal(40, floor.It![0].S);
        // A: 60 boxes at 40 per pallet = 2 pallets, B: 1 pallet -> 3 of 3.
        Assert.Equal((3, 3), (floor.Pu, floor.Mp));

        foreach (var code in new[] { "F01-01-01", "A-01-02", "B-01-01" })
        {
            var cell = heatmap.Cells.Single(c => c.LocationCode == code);
            var location = model.Locations.Single(l => l.C == code);
            Assert.Equal((cell.Band, cell.ValueText), (location.Fb, location.Ft));
        }

        Assert.Null(model.Locations.Single(l => l.C == "B-01-01").It);
    }

    [Fact]
    public async Task FloorAreasWithoutAMapRow_StillAppear_AtTheSouthEnd()
    {
        var w = await SeedAsync(NewRack("F99", "F99", 2, 1, floor: true));

        var model = await ModelAsync(w);

        var strip = model.Strips.Single(s => s.C == "F99");
        Assert.True(strip.F);
        Assert.Equal(model.Rows.Count - 1, strip.R);
        Assert.Equal(2, model.Locations.Count(l => l.Rk == strip.Id));
    }

    [Fact]
    public void TheSharedRackOrder_IsNorthToSouth_ByRackNameInNaturalOrder()
    {
        var racks = new[] { ("A", "A"), ("A1", "A"), ("B10", "B10"), ("B2", "B2"), ("Q", "Q") };

        var rows = WarehouseRackRows.Order(racks, r => r.Item1, r => r.Item2, _ => null, _ => null);

        Assert.Equal(new[] { "Q", "B10", "B2", "A,A1" }, rows.Select(r => string.Join(",", r.Select(x => x.Item1))).ToArray());
    }

    [Fact]
    public void Warehouse3D_HasItsOwnPermission_InTheRoleMatrix()
    {
        Assert.Equal("Menu.ViewWarehouse3D", GodrejWMS.Application.Common.Permissions.PermissionKeys.Menu.ViewWarehouse3D);
        Assert.Contains(GodrejWMS.Application.Common.Permissions.PermissionKeys.Menu.ViewWarehouse3D, GodrejWMS.Application.Common.Permissions.PermissionKeys.All);
        Assert.Single(GodrejWMS.Application.Common.Permissions.PermissionKeys.All, k => k == "Menu.ViewWarehouse3D");
    }

    private sealed class AllWarehouses : IWarehouseAccessService
    {
        public Task<IReadOnlyList<WarehouseOption>> GetAccessibleWarehousesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WarehouseOption>>([new WarehouseOption(1, "GCPL", "GCPL")]);

        public Task<bool> HasAccessAsync(int warehouseId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
