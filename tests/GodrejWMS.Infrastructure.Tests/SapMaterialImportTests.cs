using ClosedXML.Excel;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Features.Materials.Commands;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Services;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>The SAP-style material upload and the pallet size calculation behind it.</summary>
public class SapMaterialImportTests
{
    [Theory]
    [InlineData(400, 200, 15)]
    [InlineData(200, 400, 15)]
    [InlineData(400, 300, 10)]   // mixed strips: one orientation alone gives at most 9
    [InlineData(1200, 1000, 1)]
    [InlineData(1300, 1100, 0)]
    [InlineData(0, 200, 0)]
    public void BoxesPerLayer_BestFitOnThePallet(int length, int width, int expected) =>
        Assert.Equal(expected, PalletizationCalculator.BoxesPerLayer(1200, 1000, length, width));

    [Theory]
    [InlineData(6, 200, 6)]
    [InlineData(10, 200, 7)]     // height limit: 1520 / 200
    [InlineData(0, 200, 0)]
    [InlineData(5, 1600, 0)]
    public void RackLayers_AreTheStackNormWithinTheHeight(int stackNorm, int height, int expected) =>
        Assert.Equal(expected, PalletizationCalculator.RackLayers(stackNorm, height, 1520));

    private static readonly string[] Headers =
    [
        "Plant", "Material Number", "Material Description", "MRP Price", "Each", "Characteristic Value", "Net Weight", "Gross Weight",
        "Length", "Width", "Hight", "Volume", "Mother Brand/Level 2", "AOP Track Code Description", "Stack Norm"
    ];

    private static object[] Row(string number, string description, string characteristic, string aop = "Fast Card", int stackNorm = 10,
        double length = 40, double width = 20, double height = 20, string brand = "gk") =>
        ["P1", number, description, 10, 48, characteristic, 0.08, 0.152, length, width, height, 1, brand, aop, stackNorm];

    private static MemoryStream Sheet(params object[][] rows)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Data");
        for (var c = 0; c < Headers.Length; c++) ws.Cell(1, c + 1).Value = Headers[c];
        for (var r = 0; r < rows.Length; r++)
        {
            for (var c = 0; c < rows[r].Length; c++) ws.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(rows[r][c]);
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    private static async Task<AppDbContext> SeedAsync()
    {
        var db = TestDbContextFactory.Create();
        db.Seasons.Add(new Season { Id = 3, Code = "All", DisplayName = "All Season" });
        db.AopDescriptions.Add(new AopDescription { Code = "FAST CARD", Description = "Fast cards" });
        db.Brands.Add(new Brand { Code = "GK" });
        await db.SaveChangesAsync();
        return db;
    }

    private static Task<ImportMaterialsResult> Import(AppDbContext db, Stream file) =>
        new ImportMaterialsFromExcelHandler(db, new ClosedXmlExcelService(), new DateTimeProvider(), new Caller(),
                new EfUnitOfWork(db), Options.Create(new PalletizationOptions()))
            .Handle(new ImportMaterialsFromExcelCommand(file), CancellationToken.None);

    private sealed class Caller : GodrejWMS.Application.Common.Interfaces.ICurrentUserService
    {
        public string? UserId => "u";
        public string? UserName => "u";
        public IReadOnlyList<string> Roles => [];
        public bool IsInRole(string role) => true;
    }

    [Fact]
    public async Task NewMaterial_IsMappedWithDefaultsAndCalculatedPalletSizes()
    {
        var db = await SeedAsync();
        var result = await Import(db, Sheet(Row("000000000040019311", " fast card po10 ", " ggaf1 ")));

        Assert.Equal((1, 0, 0), (result.Created, result.Updated, result.Skipped));
        Assert.Empty(result.Warnings.Where(w => w.Contains("AOP")));
        var m = await db.Materials.Include(x => x.Brand).Include(x => x.AopDescription).SingleAsync();
        Assert.Equal(40019311, m.MaterialNumber);
        Assert.Equal(("FAST CARD PO10", "GGAF1", "GGAF1"), (m.Description, m.DesignType, m.CharacteristicValue));
        Assert.Equal((400m, 200m, 200m), (m.LengthMm, m.WidthMm, m.HeightMm));
        Assert.Equal((48, 10m, 10), (m.PackSize, m.MrpPrice, m.StackNorm));
        Assert.Equal((SkuMovementTypeIds.FastMoving, 3, (int?)null), (m.MovementTypeId, m.SeasonId, m.PreferredZoneTypeId));
        Assert.Equal(("GK", "FAST CARD"), (m.Brand!.Code, m.AopDescription!.Code));
        Assert.Equal(15 * 7, m.PalletCapacityBoxes);                                   // 7 layers fit in 1520 mm
        Assert.Equal(15 * 10, (await db.StoragePalletSizes.SingleAsync()).PalletCapacityBoxes); // floor: full Stack Norm
        Assert.Equal(0.152m * 48 * 105, m.PalletWeightKg);
        Assert.Equal("GGAF1", (await db.DesignTypes.SingleAsync()).Code);
    }

    [Fact]
    public async Task RepeatedNumberIsOneMaterial_BlockedRowsAreSkipped_AopMatchesByDescription()
    {
        var db = await SeedAsync();
        var result = await Import(db, Sheet(
            Row("000000000040000001", "Soap", "a1", aop: "fast cards", brand: "NewBrand"),
            Row("000000000040000001", "Soap", "a2"),
            Row("000000000040000001", "Soap", "A1"),
            Row("000000000040000002", "Old soap DO NOT USE", "b"),
            Row("000000000040000003", "blocked - soap", "c"),
            Row("000000000040000004", "Other", "d", aop: "No such AOP", stackNorm: 0)));

        Assert.Equal((2, 0, 2), (result.Created, result.Updated, result.Skipped));
        Assert.Equal(2, result.SkippedRows.Count);
        var first = await db.Materials.Include(x => x.AopDescription).SingleAsync(m => m.MaterialNumber == 40000001);
        Assert.Equal(("A1", "A1, A2", "FAST CARD"), (first.DesignType, first.CharacteristicValue, first.AopDescription!.Code));
        var other = await db.Materials.SingleAsync(m => m.MaterialNumber == 40000004);
        var added = await db.AopDescriptions.SingleAsync(a => a.Code == "NO SUCH AOP");
        Assert.Equal((7, 15 * 7, (int?)added.Id), (other.StackNorm, other.PalletCapacityBoxes, other.AopDescriptionId));
        Assert.Equal(("NO SUCH AOP", true), (added.Description, added.IsActive));
        Assert.Null(added.StorageMode);
        Assert.Null(added.MaxRackLevel);
        Assert.Contains(result.Warnings, w => w.Contains("new AOP Code") && w.Contains("NO SUCH AOP"));
        Assert.Contains(result.Warnings, w => w.Contains("Stack Norm blank or 0; 7 used"));
        Assert.Contains(result.Warnings, w => w.Contains("NEWBRAND"));
        Assert.Equal(2, await db.StoragePalletSizes.CountAsync());
    }

    [Fact]
    public async Task NewAop_IsAddedOnce_InactiveAndExistingMaterialsAddNothing()
    {
        var db = await SeedAsync();
        db.AopDescriptions.Add(new AopDescription { Code = "RETIRED", IsActive = false });
        db.Materials.Add(new Material { MaterialNumber = 40000009, Description = "Kept", DesignType = "D", SeasonId = 3 });
        await db.SaveChangesAsync();
        var longName = new string('X', 60);

        var result = await Import(db, Sheet(
            Row("000000000040000001", "A", "a", aop: "new one"),
            Row("000000000040000002", "B", "b", aop: "New One"),
            Row("000000000040000003", "C", "c", aop: longName),
            Row("000000000040000004", "D", "d", aop: "retired"),
            Row("000000000040000009", "E", "e", aop: "only on an existing material")));

        Assert.Equal(4, await db.AopDescriptions.CountAsync());                       // FAST CARD, RETIRED + 2 added
        var shared = await db.AopDescriptions.SingleAsync(a => a.Code == "NEW ONE");
        Assert.Equal(2, await db.Materials.CountAsync(m => m.AopDescriptionId == shared.Id));
        var cut = await db.AopDescriptions.SingleAsync(a => a.Description == longName);
        Assert.Equal(50, cut.Code.Length);
        Assert.Null((await db.Materials.SingleAsync(m => m.MaterialNumber == 40000004)).AopDescriptionId);
        Assert.Contains(result.Warnings, w => w.Contains("'RETIRED' is inactive"));
    }

    [Fact]
    public async Task ExistingMaterial_OnlyGetsTheStackNorm()
    {
        var db = await SeedAsync();
        db.Materials.Add(new Material { MaterialNumber = 40000001, Description = "Kept", DesignType = "OLD", PackSize = 12, PalletCapacityBoxes = 33, SeasonId = 3 });
        await db.SaveChangesAsync();

        var result = await Import(db, Sheet(Row("000000000040000001", "New text", "zz", stackNorm: 6)));

        Assert.Equal((0, 1), (result.Created, result.Updated));
        var m = await db.Materials.SingleAsync();
        Assert.Equal(("Kept", "OLD", 12, 33, 6), (m.Description, m.DesignType, m.PackSize, m.PalletCapacityBoxes, m.StackNorm));
        Assert.Empty(db.StoragePalletSizes);
        Assert.Empty(db.DesignTypes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData("")]
    public async Task WithoutAStackNorm_NewAndExistingMaterialsUseSeven(object cell)
    {
        var db = await SeedAsync();
        db.Materials.Add(new Material { MaterialNumber = 40000001, Description = "Kept", DesignType = "D", SeasonId = 3, PalletCapacityBoxes = 33, StackNorm = 5 });
        await db.SaveChangesAsync();
        var existing = Row("000000000040000001", "x", "a");
        existing[^1] = cell;

        var added = Row("000000000040000002", "New", "a");
        added[^1] = cell;

        var result = await Import(db, Sheet(existing, added));

        var kept = await db.Materials.SingleAsync(m => m.MaterialNumber == 40000001);
        Assert.Equal((7, 33), (kept.StackNorm, kept.PalletCapacityBoxes));
        var fresh = await db.Materials.SingleAsync(m => m.MaterialNumber == 40000002);
        Assert.Equal((7, 15 * 7), (fresh.StackNorm, fresh.PalletCapacityBoxes));        // 400x200x200: 15 per layer, 7 layers
        Assert.Equal((fresh.Id, 15 * 7), await db.StoragePalletSizes.Select(s => new ValueTuple<int, int>(s.MaterialId!.Value, s.PalletCapacityBoxes)).SingleAsync());
        Assert.Contains(result.Warnings, w => w.Contains("7 used: 2 material(s)"));
    }

    [Fact]
    public void Parser_TellsTheTwoLayoutsApart_AndNamesMissingColumns()
    {
        var excel = new ClosedXmlExcelService();
        Assert.Null(excel.TryReadSapMaterialMaster(new MemoryStream(excel.WriteMaterialMasterTemplate())));
        var sample = Assert.Single(excel.TryReadSapMaterialMaster(new MemoryStream(excel.WriteSapMaterialTemplate()))!);
        Assert.Equal((40019311L, 400m, 6), (sample.MaterialNumber, sample.LengthMm, sample.StackNorm));

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Data");
        ws.Cell(1, 1).Value = "Material Number";
        ws.Cell(1, 2).Value = "Stack Norm";
        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        var error = Assert.Throws<InvalidOperationException>(() => excel.TryReadSapMaterialMaster(stream));
        Assert.Contains("Hight", error.Message);
    }

    [Fact]
    public async Task TwoDifferentNumbersWithTheSameLast8Digits_AreAnError_AndNothingIsCreated()
    {
        using var db = await SeedAsync();

        var result = await Import(db, Sheet(
            Row("000000000040000005", "Good one", "a"),
            Row("000000000040000001", "Soap", "a"),
            Row("000000000140000001", "Other soap", "b")));

        var error = Assert.Single(result.Errors);
        Assert.Contains("000000000040000001", error);
        Assert.Contains("000000000140000001", error);
        Assert.Contains("40000001", error);
        Assert.Contains("row", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((0, 0), (result.Created, result.Updated));
        Assert.Empty(db.Materials);
    }

    [Fact]
    public async Task EveryProblemIsListedWithItsRow_AndNothingIsSaved_EvenTheGoodRows()
    {
        using var db = await SeedAsync();

        var result = await Import(db, Sheet(
            Row("000000000040000005", "Good one", "a"),
            Row("ABC", "No code", "a"),
            Row("000000000040000006", "", "a")));

        Assert.Equal(2, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.StartsWith("Row 3:"));
        Assert.Contains(result.Errors, e => e.StartsWith("Row 4:") && e.Contains("Description"));
        Assert.Empty(db.Materials);
        Assert.Empty(db.DesignTypes);
    }
}
