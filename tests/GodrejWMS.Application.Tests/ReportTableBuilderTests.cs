using GodrejWMS.Application.Features.Reports.Core;

namespace GodrejWMS.Application.Tests;

public sealed class ReportTableBuilderTests
{
    private sealed record Row(int Id, int WarehouseId, string MaterialDescription, decimal QuantityBoxes, bool IsConfirmed,
        DateTimeOffset? CreatedAt, string Unused, IReadOnlyList<string> Nested);

    [Fact]
    public void Build_UsesReadableHeaders_AndDropsKeysEmptyColumnsAndCollections()
    {
        var rows = new[]
        {
            new Row(1, 7, "AER SPRAY", 12.50m, true, new DateTimeOffset(2026, 11, 20, 18, 30, 0, TimeSpan.Zero), "", ["x"]),
            new Row(2, 7, "AER GEL", 3m, false, null, "", ["y"])
        };

        var (headers, table) = ReportTableBuilder.Build(rows);

        Assert.Equal(["Material Description", "Quantity Boxes", "Is Confirmed", "Created At"], headers);
        Assert.Equal(["AER SPRAY", "12.5", "Yes", "2026-11-21 00:00"], table[0]);
        Assert.Equal(["AER GEL", "3", "No", ""], table[1]);
    }

    [Fact]
    public void Build_WithNoRows_StillReturnsTheColumnHeaders()
    {
        var (headers, table) = ReportTableBuilder.Build(Array.Empty<Row>());

        Assert.Contains("Material Description", headers);
        Assert.Empty(table);
    }
}
