using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Locations;
using GodrejWMS.Application.Features.Locations.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

public class LocationLabelTests
{
    private sealed class Access : IWarehouseAccessService
    {
        public Task<IReadOnlyList<WarehouseOption>> GetAccessibleWarehousesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WarehouseOption>>([new WarehouseOption(1, "GDR1", "Godrej 1")]);
        public Task<bool> HasAccessAsync(int warehouseId, CancellationToken cancellationToken = default) => Task.FromResult(warehouseId == 1);
    }

    private static async Task<AppDbContext> SeedAsync()
    {
        var db = TestDbContextFactory.Create();
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GDR1", Name = "Godrej 1" });
        Rack New(string code, string name) => new() { WarehouseId = 1, Code = code, Name = name, Columns = 3, Levels = 2, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        var a = New("A", "A");
        var a1 = New("A1", "A");
        // added out of order on purpose
        foreach (var (column, level) in new[] { (2, 1), (1, 2), (10, 1), (1, 1), (2, 2) })
        {
            a.PalletPositions.Add(new PalletPosition { Column = column, Level = level, LocationCode = $"A-{column:00}-{level:00}", MaxPallets = 1 });
        }

        a.PalletPositions.Add(new PalletPosition { Column = 3, Level = 1, LocationCode = "A-03-01", MaxPallets = 1, IsActive = false });
        a.PalletPositions.Add(new PalletPosition { Column = 3, Level = 2, LocationCode = "VL-1", MaxPallets = 1, IsVirtual = true });
        a1.PalletPositions.Add(new PalletPosition { Column = 11, Level = 1, LocationCode = "A-11-01", MaxPallets = 1 });
        db.Racks.AddRange(a, a1);
        await db.SaveChangesAsync();
        return db;
    }

    private static Task<IReadOnlyList<LocationLabelDto>> Labels(AppDbContext db, string rack, string? from = null, string? to = null, int warehouse = 1) =>
        new GetLocationLabelsHandler(db, new Access()).Handle(new GetLocationLabelsQuery(warehouse, rack, from, to), default);

    [Fact]
    public async Task ListsEachRackCodeSeparately_CountingOnlyRealActiveLocations()
    {
        using var db = await SeedAsync();
        var racks = await new GetLocationLabelRacksHandler(db, new Access()).Handle(new GetLocationLabelRacksQuery(1), default);
        Assert.Equal([("A", 5), ("A1", 1)], racks.Select(r => (r.RackCode, r.Locations)));
    }

    [Fact]
    public async Task ReturnsTheRackInColumnThenLevelOrder_AndHonoursAnInclusiveRange()
    {
        using var db = await SeedAsync();
        Assert.Equal(["A-01-01", "A-01-02", "A-02-01", "A-02-02", "A-10-01"], (await Labels(db, "a")).Select(l => l.LocationCode));
        Assert.Equal(["A-01-02", "A-02-01"], (await Labels(db, "A", "A-01-02", "a-02-01")).Select(l => l.LocationCode));
        Assert.Equal(["A-02-02"], (await Labels(db, "A", "A-02-02", "A-02-02")).Select(l => l.LocationCode));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Labels(db, "A", "A-10-01", "A-01-01"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Labels(db, "A", "A-11-01"));   // another rack's location
        await Assert.ThrowsAsync<InvalidOperationException>(() => Labels(db, "A", "A-03-01"));   // inactive
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Labels(db, "A", warehouse: 2));
    }

    [Theory]
    [InlineData(LabelPdfOrientation.Landscape, "[0 0 288 216]", "")]
    [InlineData(LabelPdfOrientation.UpsideDown, "[0 0 288 216]", "-1 0 0 -1 288 216 cm")]
    [InlineData(LabelPdfOrientation.TurnedClockwise, "[0 0 216 288]", "0 -1 1 0 0 288 cm")]
    [InlineData(LabelPdfOrientation.TurnedAnticlockwise, "[0 0 216 288]", "0 1 -1 0 216 0 cm")]
    public void Pdf_HasOneLabelSizedPagePerLocation_WithAValidCrossReference(LabelPdfOrientation orientation, string pageBox, string turn)
    {
        var modules = new bool[21, 21];
        modules[0, 0] = modules[0, 1] = modules[20, 20] = true;
        var pdf = LocationLabelPdf.Create([new("A-01-01", modules), new("A-(2)\\x", modules)], orientation);
        var text = Encoding.Latin1.GetString(pdf);

        Assert.StartsWith("%PDF-", text);
        Assert.Contains("/Count 2", text);
        Assert.Contains("/PrintScaling /None", text);
        Assert.Equal(2, Regex.Matches(text, Regex.Escape("/MediaBox " + pageBox)).Count);
        // every cross-reference entry points at the object it names
        var xref = int.Parse(Regex.Match(text, @"startxref\n(\d+)").Groups[1].Value);
        Assert.StartsWith("xref", text[xref..]);
        var offsets = Regex.Matches(text[xref..], @"(\d{10}) 00000 n").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.Equal(7, offsets.Count);
        for (var i = 0; i < offsets.Count; i++) Assert.StartsWith($"{i + 1} 0 obj", text[offsets[i]..]);

        var pages = Streams(pdf);
        Assert.Equal(2, pages.Count);
        Assert.Contains("(A-01-01) Tj", pages[0]);
        Assert.Contains("(A-\\(2\\)\\\\x) Tj", pages[1]);
        Assert.Equal(2, Regex.Matches(pages[0], " re\n").Count);          // the two neighbouring modules are one rectangle
        if (turn.Length > 0) Assert.Contains(turn, pages[0]);
        else Assert.DoesNotContain(" cm", pages[0]);
    }

    private static List<string> Streams(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        return Regex.Matches(text, @"/Length (\d+) /Filter /FlateDecode >>\nstream\n").Select(m =>
        {
            using var zlib = new ZLibStream(new MemoryStream(pdf, m.Index + m.Length, int.Parse(m.Groups[1].Value)), CompressionMode.Decompress);
            using var reader = new StreamReader(zlib);
            return reader.ReadToEnd();
        }).ToList();
    }
}
