using ClosedXML.Excel;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Models;
using GodrejWMS.Application.Features.AopDescriptionLocationPreferences.Commands;
using GodrejWMS.Application.Features.AopDescriptionLocationPreferences.Queries;
using GodrejWMS.Application.Features.AopDescriptions.Commands;
using GodrejWMS.Application.Features.AopDescriptions.Queries;
using GodrejWMS.Application.Features.Locations.Commands;
using GodrejWMS.Application.Features.LocationTypes.Commands;
using GodrejWMS.Application.Features.Materials.Commands;
using GodrejWMS.Application.Features.Materials.Dtos;
using GodrejWMS.Application.Features.Racks.Commands;
using GodrejWMS.Application.Features.Warehouses.Commands;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>Step 2 of floor storage: the setup screens' commands (location type switches, Add Location, AOP / material storage
/// rules and their Excel files, mapping priority) and the guards that keep racks and system locations as they were.</summary>
public class FloorSetupScreensTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Clock TestClock = new();
    private static readonly User TestUser = new();

    // ───────────────────────── Location Types ─────────────────────────

    private static AppDbContext WithTypes()
    {
        var db = TestDbContextFactory.Create();
        db.LocationTypes.AddRange(
            new LocationType { Id = LocationTypeIds.Rack, Code = "Rack", DisplayName = "Rack", AllowPkmMixing = false, AutoPutaway = true },
            new LocationType { Id = LocationTypeIds.Floor, Code = "Floor", DisplayName = "Floor", AllowMixedMaterials = true, AllowPkmMixing = true, DefaultMaxPallets = 3 },
            new LocationType { Id = LocationTypeIds.Virtual, Code = "Virtual", DisplayName = "Virtual", AllowPkmMixing = true, AutoPutaway = true },
            new LocationType { Id = 50, Code = "MEZZ", DisplayName = "Mezzanine" });
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task LocationTypes_SwitchesSave_NullKeeps_ZeroClears_AndVirtualIsFixed()
    {
        var db = WithTypes();
        await new UpdateLocationTypesHandler(db, TestClock, TestUser).Handle(new UpdateLocationTypesCommand(
        [
            new LocationTypeAssignment(LocationTypeIds.Floor, "Floor", null, 30, true, AutoPutaway: true, DefaultMaxPallets: 0),
            new LocationTypeAssignment(LocationTypeIds.Rack, "Rack", null, 10, true), // an older caller: switches untouched
            new LocationTypeAssignment(LocationTypeIds.Virtual, "Overflow", null, 130, false, false, false, false, 5)
        ]), Ct);

        var types = await db.LocationTypes.AsNoTracking().ToDictionaryAsync(t => t.Id);
        Assert.True(types[LocationTypeIds.Floor].AutoPutaway);
        Assert.True(types[LocationTypeIds.Floor].AllowMixedMaterials);
        Assert.Null(types[LocationTypeIds.Floor].DefaultMaxPallets);
        Assert.Equal((false, true), (types[LocationTypeIds.Rack].AllowPkmMixing, types[LocationTypeIds.Rack].AutoPutaway));
        var virtualType = types[LocationTypeIds.Virtual];
        Assert.Equal((true, true, true, (int?)null), (virtualType.IsActive, virtualType.AllowPkmMixing, virtualType.AutoPutaway, virtualType.DefaultMaxPallets));
    }

    [Fact]
    public async Task LocationTypes_BuiltInCantBeDeleted_ANewTypeStartsSwitchedOff()
    {
        var db = WithTypes();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DeleteLocationTypeHandler(db).Handle(new DeleteLocationTypeCommand(LocationTypeIds.Floor), Ct));
        Assert.Contains("built-in", error.Message);

        var id = await new CreateLocationTypeHandler(db, TestClock, TestUser).Handle(new CreateLocationTypeCommand("RACK2", "Rack 2", null, 5), Ct);
        var created = await db.LocationTypes.FindAsync(id);
        Assert.Equal((false, false, false), (created!.AllowMixedMaterials, created.AllowPkmMixing, created.AutoPutaway));
        await new DeleteLocationTypeHandler(db).Handle(new DeleteLocationTypeCommand(50), Ct); // a custom type still can be
    }

    [Fact]
    public async Task Warehouse_PkmMixingField_IsAcceptedButIgnored()
    {
        var db = TestDbContextFactory.Create();
        var warehouse = new Warehouse { Code = "W1", Name = "W1", AllowPkmMixing = false, WarehouseCategoryId = 1, CityId = 1 };
        db.Warehouses.Add(warehouse);
        await db.SaveChangesAsync();

        await new UpdateWarehouseHandler(db).Handle(new UpdateWarehouseCommand(warehouse.Id, "W1", "Renamed", 1, 1, null, AllowPkmMixing: true, IsActive: true), Ct);

        var saved = await db.Warehouses.AsNoTracking().SingleAsync();
        Assert.Equal(("Renamed", false), (saved.Name, saved.AllowPkmMixing));
    }

    // ───────────────────────── Add Location ─────────────────────────

    private sealed record Area(AppDbContext Db, Rack Floor, Rack Racks);

    private static async Task<Area> SeedAreaAsync()
    {
        var db = WithTypes();
        var floor = new Rack { Code = "FL", Name = "FL", FromColumn = 1, Columns = 2, Levels = 1, StartingDistancePriority = 100, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        foreach (var column in new[] { 1, 2 })
        {
            floor.PalletPositions.Add(new PalletPosition
            {
                Column = column, Level = 1, LocationCode = $"FL-{column:00}-01", LocationTypeId = LocationTypeIds.Floor,
                ZoneTypeId = ZoneTypeIds.Fast, MaxPallets = 3, DistancePriority = 99 + column
            });
        }

        var racks = new Rack { Code = "A", Name = "A", FromColumn = 1, Columns = 1, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        racks.PalletPositions.Add(new PalletPosition { Column = 1, Level = 1, LocationCode = "A-01-01", MaxPallets = 1, IsActive = false });
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "W1", Name = "W1", WarehouseCategoryId = 1, CityId = 1 });
        db.Racks.AddRange(floor, racks);
        await db.SaveChangesAsync();
        return new Area(db, floor, racks);
    }

    private static CreatePalletPositionHandler AddHandler(AppDbContext db) => new(db, new AllWarehouses(), TestClock, TestUser);

    [Fact]
    public async Task AddLocation_NextFloorNumber_TakesTheAreaDefaults()
    {
        var a = await SeedAreaAsync();
        var preview = await new GetNewLocationPreviewHandler(a.Db).Handle(new GetNewLocationPreviewQuery(a.Floor.Id, 1, 1), Ct);
        Assert.Equal((NewLocationStatus.ExistsActive, 3), (preview.Status, preview.NextFreeColumn));

        var result = await AddHandler(a.Db).Handle(new CreatePalletPositionCommand(a.Floor.Id, 3, 1), Ct);

        var added = await a.Db.PalletPositions.AsNoTracking().SingleAsync(p => p.Id == result.PalletPositionId);
        Assert.Equal("FL-03-01", added.LocationCode);
        Assert.Equal((LocationTypeIds.Floor, ZoneTypeIds.Fast, 3, 102), (added.LocationTypeId, added.ZoneTypeId, added.MaxPallets, added.DistancePriority));
        Assert.True(result.WidenedRack);
        var rack = await a.Db.Racks.AsNoTracking().SingleAsync(r => r.Id == a.Floor.Id);
        Assert.Equal((1, 3), (rack.FromColumn, rack.Columns));
    }

    [Fact]
    public async Task AddLocation_ExistingCodes_AreRefused_InactiveOnlyByReactivation()
    {
        var a = await SeedAreaAsync();
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AddHandler(a.Db).Handle(new CreatePalletPositionCommand(a.Floor.Id, 2, 1), Ct));
        Assert.Contains("already exists", duplicate.Message);

        var inactive = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AddHandler(a.Db).Handle(new CreatePalletPositionCommand(a.Racks.Id, 1, 1), Ct));
        Assert.Contains("Reactivate", inactive.Message);

        var result = await AddHandler(a.Db).Handle(new CreatePalletPositionCommand(a.Racks.Id, 1, 1, ReactivateExisting: true), Ct);
        Assert.True(result.Reactivated);
        Assert.Equal(1, await a.Db.PalletPositions.CountAsync(p => p.LocationCode == "A-01-01" && p.IsActive));
    }

    [Fact]
    public async Task AddLocation_CodeUsedByAnotherRack_IsRefused_SystemRackToo()
    {
        var a = await SeedAreaAsync();
        // A second rack row named FL (another segment) can't create FL-01-01 again.
        var segment = new Rack { Code = "FL2", Name = "FL", FromColumn = 5, Columns = 1, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        var overflow = new Rack { Code = "OV", Name = "OV", IsSystem = true, Columns = 1, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        a.Db.Racks.AddRange(segment, overflow);
        await a.Db.SaveChangesAsync();

        var preview = await new GetNewLocationPreviewHandler(a.Db).Handle(new GetNewLocationPreviewQuery(segment.Id, 1, 1), Ct);
        Assert.Equal(NewLocationStatus.TakenElsewhere, preview.Status);
        // FL (columns 1-2) is followed by FL2's column 5 onwards: the suggested next number for FL skips nothing yet (3),
        // and once FL-03-01 exists elsewhere it moves past it.
        a.Db.PalletPositions.Add(new PalletPosition { RackId = segment.Id, Column = 3, Level = 1, LocationCode = "FL-03-01", MaxPallets = 3 });
        await a.Db.SaveChangesAsync();
        var floorPreview = await new GetNewLocationPreviewHandler(a.Db).Handle(new GetNewLocationPreviewQuery(a.Floor.Id, 1, 1), Ct);
        Assert.Equal(4, floorPreview.NextFreeColumn);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AddHandler(a.Db).Handle(new CreatePalletPositionCommand(segment.Id, 1, 1), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => AddHandler(a.Db).Handle(new CreatePalletPositionCommand(overflow.Id, 1, 1), Ct));
    }

    [Fact]
    public async Task AddLocation_OutsideTheRange_SurvivesALaterRackEdit()
    {
        var a = await SeedAreaAsync();
        await AddHandler(a.Db).Handle(new CreatePalletPositionCommand(a.Floor.Id, 4, 1), Ct);
        var rack = await a.Db.Racks.AsNoTracking().SingleAsync(r => r.Id == a.Floor.Id);

        // Editing the area with the range it now shows (1-4) keeps FL-04-01 and fills the gap at column 3.
        await new UpdateRackHandler(a.Db, TestClock, TestUser).Handle(new UpdateRackCommand(
            rack.Id, "FL", "FL", rack.FromColumn, rack.FromColumn + rack.Columns - 1, rack.Levels, 1, 1, 1,
            LocationTypeIds.Floor, LocationSubtypeIds.Good, ZoneTypeIds.Fast, 100, 3), Ct);

        var codes = await a.Db.PalletPositions.Where(p => p.RackId == rack.Id).OrderBy(p => p.Column).Select(p => p.LocationCode).ToListAsync();
        Assert.Equal(["FL-01-01", "FL-02-01", "FL-03-01", "FL-04-01"], codes);
    }

    // ───────────────────────── AOP Descriptions and materials ─────────────────────────

    [Fact]
    public async Task Aop_StorageFields_SaveAndClear_WithTheFloorPalletSize()
    {
        var db = WithTypes();
        var id = await new CreateAopDescriptionHandler(db, TestClock, TestUser).Handle(
            new CreateAopDescriptionCommand("SOAP", null, StorageMode.FloorOnly, null, 60), Ct);
        var dto = (await new GetAopDescriptionsHandler(db).Handle(new GetAopDescriptionsQuery(), Ct)).Single();
        Assert.Equal((StorageMode.FloorOnly, (int?)60), (dto.StorageMode, dto.FloorPalletCapacityBoxes));

        await new UpdateAopDescriptionHandler(db, TestClock, TestUser).Handle(
            new UpdateAopDescriptionCommand(id, "SOAP", null, true, StorageMode.RackAndFloor, 3, null), Ct);

        dto = (await new GetAopDescriptionsHandler(db).Handle(new GetAopDescriptionsQuery(), Ct)).Single();
        Assert.Equal((StorageMode.RackAndFloor, (int?)3, (int?)null), (dto.StorageMode, dto.MaxRackLevel, dto.FloorPalletCapacityBoxes));
        Assert.Empty(db.StoragePalletSizes);
    }

    [Fact]
    public async Task MaterialLists_GiveNoAopFloorSize_ToAMaterialWithoutAnAopCode()
    {
        // A material with no AOP Code must not pick up another material's floor size as its "AOP floor size" (a null-safe comparison
        // matched every material-level row - wrong, and on production data it scanned the whole table per material and timed out the export).
        var (db, withAop, aop) = await SeedMaterialAsync();
        if (!db.SkuMovementTypes.Any()) db.SkuMovementTypes.Add(new SkuMovementType { Id = SkuMovementTypeIds.SlowMoving, Code = "SLOW", DisplayName = "Slow-moving" });
        if (!db.Seasons.Any()) db.Seasons.Add(new Season { Id = SeasonIds.Rainy, Code = "RAINY", DisplayName = "Rainy" });
        db.StoragePalletSizes.Add(new StoragePalletSize { AopDescriptionId = aop.Id, LocationTypeId = LocationTypeIds.Floor, PalletCapacityBoxes = 45 });
        var noAop = new Material
        {
            MaterialNumber = 40000002, Description = "M2", DesignType = "D1", PackSize = 24, GrossWeightKg = 0.5m, LengthMm = 100,
            WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 40, SeasonId = SeasonIds.Rainy, MovementTypeId = SkuMovementTypeIds.SlowMoving
        };
        db.Materials.Add(noAop);
        await db.SaveChangesAsync();

        var list = await new GodrejWMS.Application.Features.Materials.Queries.GetMaterialsHandler(db)
            .Handle(new GodrejWMS.Application.Features.Materials.Queries.GetMaterialsQuery(PageSize: 100), Ct);
        var single = await new GodrejWMS.Application.Features.Materials.Queries.GetMaterialByIdHandler(db)
            .Handle(new GodrejWMS.Application.Features.Materials.Queries.GetMaterialByIdQuery(noAop.Id), Ct);

        var listed = list.Items.Single(m => m.Id == noAop.Id);
        Assert.Null(listed.AopFloorPalletCapacityBoxes);
        Assert.Null(listed.EffectiveFloorPalletCapacityBoxes);
        Assert.Null(single.AopFloorPalletCapacityBoxes);
        Assert.Null(single.FloorPalletCapacityBoxes);
        // The material with an AOP Code still gets both sizes.
        var mapped = list.Items.Single(m => m.Id == withAop.Id);
        Assert.Equal((30, 45), (mapped.FloorPalletCapacityBoxes, mapped.AopFloorPalletCapacityBoxes));
    }

    private static async Task<(AppDbContext Db, Material Material, AopDescription Aop)> SeedMaterialAsync()
    {
        var db = WithTypes();
        var aop = new AopDescription { Code = "SOAP", StorageMode = StorageMode.RackAndFloor };
        var brand = new Brand { Code = "GK", Description = "GK" };
        db.DesignTypes.Add(new DesignType { Code = "D1", IsActive = true });
        var material = new Material
        {
            MaterialNumber = 40000001, Description = "M1", DesignType = "D1", PackSize = 24, GrossWeightKg = 0.5m, LengthMm = 100,
            WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 40, SeasonId = SeasonIds.Rainy, MovementTypeId = SkuMovementTypeIds.SlowMoving,
            AopDescription = aop, Brand = brand, StorageMode = StorageMode.FloorOnly, MaxRackLevel = 2
        };
        db.Materials.Add(material);
        await db.SaveChangesAsync();
        db.StoragePalletSizes.Add(new StoragePalletSize { MaterialId = material.Id, LocationTypeId = LocationTypeIds.Floor, PalletCapacityBoxes = 30 });
        await db.SaveChangesAsync();
        return (db, material, aop);
    }

    private static UpdateMaterialCommand UpdateOf(Material m, MaterialStorageOverride? storage) => new(
        m.Id, m.MaterialNumber, "Renamed", m.BrandId!.Value, m.AopDescriptionId!.Value, m.DesignType, null, m.PackSize, 0, m.LengthMm, m.WidthMm,
        m.HeightMm, 0, m.GrossWeightKg, m.PalletCapacityBoxes, m.MovementTypeId, m.SeasonId, true, Storage: storage);

    [Fact]
    public async Task Material_UpdateWithoutStorage_KeepsTheOverrides_WithStorage_SetsThemExactly()
    {
        var (db, material, _) = await SeedMaterialAsync();
        var handler = new UpdateMaterialHandler(db, TestClock, TestUser);

        await handler.Handle(UpdateOf(material, null), Ct); // e.g. the Nexa assistant, which doesn't know about storage
        var saved = await db.Materials.AsNoTracking().SingleAsync();
        Assert.Equal(("Renamed", StorageMode.FloorOnly, (int?)2), (saved.Description, saved.StorageMode, saved.MaxRackLevel));
        Assert.Equal(30, (await db.StoragePalletSizes.SingleAsync()).PalletCapacityBoxes);

        await handler.Handle(UpdateOf(material, new MaterialStorageOverride(null, null, null)), Ct);
        saved = await db.Materials.AsNoTracking().SingleAsync();
        Assert.Equal((null, (int?)null), (saved.StorageMode, saved.MaxRackLevel));
        Assert.Empty(db.StoragePalletSizes);
    }

    [Fact]
    public async Task MaterialImport_OldFileLeavesOverrides_NewColumnsSetAndClearThem()
    {
        var (db, _, _) = await SeedMaterialAsync();
        var excel = new ClosedXmlExcelService();
        var handler = new ImportMaterialsFromExcelHandler(db, excel, TestClock, TestUser,
            new GodrejWMS.Infrastructure.Services.EfUnitOfWork((GodrejWMS.Infrastructure.Persistence.AppDbContext)db),
            Microsoft.Extensions.Options.Options.Create(new GodrejWMS.Application.Common.PalletizationOptions()));

        var old = await handler.Handle(new ImportMaterialsFromExcelCommand(MaterialSheet(storage: null)), Ct);
        Assert.Equal((1, 0), (old.Updated, old.Errors.Count));
        Assert.Equal(StorageMode.FloorOnly, (await db.Materials.AsNoTracking().SingleAsync()).StorageMode);

        var withRules = await handler.Handle(new ImportMaterialsFromExcelCommand(MaterialSheet(storage: ("Rack only", "Level 2 (-03)", ""))), Ct);
        Assert.Empty(withRules.Errors);
        var saved = await db.Materials.AsNoTracking().SingleAsync();
        Assert.Equal((StorageMode.RackOnly, (int?)3), (saved.StorageMode, saved.MaxRackLevel));
        Assert.Empty(db.StoragePalletSizes);

        var bad = await handler.Handle(new ImportMaterialsFromExcelCommand(MaterialSheet(storage: ("Mezzanine", "", "abc"))), Ct);
        Assert.Contains("Storage Rule 'Mezzanine'", Assert.Single(bad.Errors));
    }

    private static MemoryStream MaterialSheet((string Rule, string Level, string Floor)? storage)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("MaterialMaster");
        string[] headers = ["Material Number", "Material Description", "Brand Code", "AOP Code", "Design Type", "PK Size", "MRP Price", "Characteristic Value",
            "Length", "Width", "Hight", "Volume", "Net Weight", "Gross Weight", "Pallet Size", "Weight (KG)", "Season", "Velocity"];
        object[] values = [40000001, "M1", "GK", "SOAP", "D1", 24, 10, "", 100, 100, 100, 1, 0.1, 0.5, 40, 1, "Rainy", "SlowMoving"];
        if (storage is { } s)
        {
            headers = [.. headers, "Storage Rule", "Highest Rack Level", "Floor Pallet Size"];
            values = [.. values, s.Rule, s.Level, s.Floor];
        }

        for (var c = 0; c < headers.Length; c++)
        {
            ws.Cell(1, c + 1).Value = headers[c];
            ws.Cell(2, c + 1).Value = XLCellValue.FromObject(values[c]);
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public async Task AopImport_CreatesAndUpdates_MissingColumnsKeepValues_BadRowsAreListed()
    {
        var db = WithTypes();
        db.AopDescriptions.Add(new AopDescription { Code = "SOAP", Description = "Soap", StorageMode = StorageMode.RackOnly, MaxRackLevel = 2 });
        await db.SaveChangesAsync();
        var excel = new ClosedXmlExcelService();

        var file = new MemoryStream(excel.WriteSheets([new ExcelSheet("AOP", ["AOP Code", "Floor Pallet Size", "Highest Rack Level"],
        [
            ["soap", 60, ""],
            ["HAIR", 45, "Ground"],
            ["BAD", -5, "Level 9 (-99)"]
        ])]));
        var result = await new ImportAopDescriptionsFromExcelHandler(db, excel, TestClock, TestUser).Handle(new ImportAopDescriptionsFromExcelCommand(file), Ct);

        Assert.Equal((1, 1), (result.Created, result.Updated));
        Assert.Contains("Row 4 (BAD)", Assert.Single(result.Errors));
        var dtos = (await new GetAopDescriptionsHandler(db).Handle(new GetAopDescriptionsQuery(), Ct)).ToDictionary(d => d.Code);
        // SOAP: no Storage Rule column, so it stays Rack only; the blank level clears the limit.
        Assert.Equal((StorageMode.RackOnly, (int?)null, (int?)60, "Soap"),
            (dtos["SOAP"].StorageMode!.Value, dtos["SOAP"].MaxRackLevel, dtos["SOAP"].FloorPalletCapacityBoxes, dtos["SOAP"].Description));
        Assert.Equal(((int?)1, (int?)45), (dtos["HAIR"].MaxRackLevel, dtos["HAIR"].FloorPalletCapacityBoxes));
    }

    [Theory]
    [InlineData("Ground", 1)]
    [InlineData("Ground (-01)", 1)]
    [InlineData("Level 2", 3)]
    [InlineData("Level 2 (-03)", 3)]
    [InlineData("-03", 3)]
    [InlineData("3", 3)]
    public void LevelText_IsReadAsShownOnScreen(string text, int expected)
    {
        Assert.True(StorageRuleFields.TryParseLevel(text, out var level));
        Assert.Equal(expected, level);
        Assert.Equal(text.StartsWith("Level 2", StringComparison.Ordinal) ? "Level 2 (-03)" : StorageRuleFields.LevelText(expected), StorageRuleFields.LevelText(level));
    }

    // ───────────────────────── AOP mapping ─────────────────────────

    [Fact]
    public async Task Mapping_KeepsPriority_AndWarnsWhenTheRuleSkipsTheRange()
    {
        var a = await SeedAreaAsync();
        var floorOnly = new AopDescription { Code = "FLOOR-AOP", StorageMode = StorageMode.FloorOnly };
        var levelLimited = new AopDescription { Code = "LOW-AOP", MaxRackLevel = 1 };
        var rack = new Rack { Code = "B", Name = "B", Columns = 1, Levels = 2, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        rack.PalletPositions.Add(new PalletPosition { Column = 1, Level = 1, LocationCode = "B-01-01", MaxPallets = 1, LocationTypeId = LocationTypeIds.Rack });
        rack.PalletPositions.Add(new PalletPosition { Column = 1, Level = 2, LocationCode = "B-01-02", MaxPallets = 1, LocationTypeId = LocationTypeIds.Rack });
        a.Db.AddRange(floorOnly, levelLimited, rack);
        await a.Db.SaveChangesAsync();
        var create = new CreateAopDescriptionLocationPreferenceHandler(a.Db, TestClock, TestUser);
        var floor1 = a.Floor.PalletPositions.Single(p => p.Column == 1);
        var floor2 = a.Floor.PalletPositions.Single(p => p.Column == 2);
        var b1 = rack.PalletPositions.Single(p => p.Level == 1);
        var b2 = rack.PalletPositions.Single(p => p.Level == 2);

        await create.Handle(new CreateAopDescriptionLocationPreferenceCommand(floorOnly.Id, floor1.Id, floor2.Id, Priority: 2), Ct);
        await create.Handle(new CreateAopDescriptionLocationPreferenceCommand(floorOnly.Id, b1.Id, b1.Id), Ct);
        await create.Handle(new CreateAopDescriptionLocationPreferenceCommand(levelLimited.Id, b1.Id, b2.Id), Ct);

        var rows = await new GetAopDescriptionLocationPreferencesHandler(a.Db).Handle(new GetAopDescriptionLocationPreferencesQuery(), Ct);
        var floorRange = rows.Single(r => r.AopCode == "FLOOR-AOP" && r.RackCode == "FL");
        Assert.Equal((2, "Floor", (string?)null), (floorRange.Priority, floorRange.LocationTypeName, floorRange.RuleWarning));
        Assert.Contains("Floor only", rows.Single(r => r.AopCode == "FLOOR-AOP" && r.RackCode == "B").RuleWarning);
        Assert.Contains("levels above it", rows.Single(r => r.AopCode == "LOW-AOP").RuleWarning);
    }

    // ───────────────────────── System locations ─────────────────────────

    [Fact]
    public async Task VirtualType_IsReservedForSystemLocations()
    {
        var a = await SeedAreaAsync();
        var floor1 = a.Floor.PalletPositions.Single(p => p.Column == 1);
        var handler = new UpdatePalletPositionLabelHandler(a.Db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(new UpdatePalletPositionLabelCommand(
            floor1.Id, null, LocationTypeIds.Virtual, LocationSubtypeIds.Good, ZoneTypeIds.Fast, 1, 3, true), Ct));

        var overflow = new Rack { Code = "OV", Name = "OV", IsSystem = true, Columns = 1, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        var virtualLocation = new PalletPosition { Column = 1, Level = 1, LocationCode = "VL-1", IsVirtual = true, MaxPallets = 1, LocationTypeId = LocationTypeIds.Virtual };
        overflow.PalletPositions.Add(virtualLocation);
        a.Db.Racks.Add(overflow);
        await a.Db.SaveChangesAsync();

        // An old export lists virtual locations as Floor; saving it back must not retype them.
        await handler.Handle(new UpdatePalletPositionLabelCommand(virtualLocation.Id, null, LocationTypeIds.Floor, LocationSubtypeIds.Good, ZoneTypeIds.Fast, 1, 1, true), Ct);
        Assert.Equal(LocationTypeIds.Virtual, (await a.Db.PalletPositions.AsNoTracking().SingleAsync(p => p.Id == virtualLocation.Id)).LocationTypeId);
    }

    // ───────────────────────── fakes ─────────────────────────

    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 12, 18, 6, 0, 0, TimeSpan.Zero);
        public DateOnly Today => new(2026, 12, 18);
    }

    private sealed class User : ICurrentUserService
    {
        public string? UserId => "test-user";
        public string? UserName => "test";
        public IReadOnlyList<string> Roles => ["Superadmin"];
        public bool IsInRole(string role) => true;
    }

    private sealed class AllWarehouses : IWarehouseAccessService
    {
        public Task<IReadOnlyList<WarehouseOption>> GetAccessibleWarehousesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WarehouseOption>>([]);
        public Task<bool> HasAccessAsync(int warehouseId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
