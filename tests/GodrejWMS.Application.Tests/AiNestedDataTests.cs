using GodrejWMS.Application.Features.Racks.Dtos;
using GodrejWMS.Application.Features.Reports.Core;
using Xunit;

namespace GodrejWMS.Application.Tests;

public class AiNestedDataTests
{
    private sealed record Line(long Material, decimal Boxes);
    private sealed record Holder(string Name, IReadOnlyList<Line> Stock, Line? Single);

    [Fact]
    public void NestedLists_AndObjects_AreShownAsReadableJson_NeverAsATypeName()
    {
        var (columns, rows) = AiResultFlattener.FlattenAnalyticsRows([new Holder("A-01-01", [new Line(40063613, 12), new Line(40063700, 3)], new Line(1, 2))]);

        Assert.Equal(["Name", "Stock", "Single"], columns);
        Assert.Contains("\"material\":40063613", rows[0]["Stock"]);
        Assert.Contains("\"boxes\":3", rows[0]["Stock"]);
        Assert.DoesNotContain("System.", rows[0]["Stock"]);
        Assert.DoesNotContain("System.", rows[0]["Single"]);
    }

    private static PalletPositionDto Position(params PalletPositionStockDto[] stock) =>
        new(1, 1, "A-01-01", null, 1, 1, 1, "Rack", "Rack", 1, "Good", "Good", 1, "Fast", "Fast", 1, 1, 84, 9, 75, false, true, stock);

    [Fact]
    public void LocationLookup_ListsEveryMaterialStoredThere_OneRowEach()
    {
        var tool = AnalyticsToolCatalog.Tools.Single(t => t.Name == "LocationLookup");
        var dto = Position(new PalletPositionStockDto(40066504, "HIT CIK 400ML", "D", "NOV|2026", "Good", "Good", 6), new PalletPositionStockDto(40041526, "AER SPRAY 220ml", "D", "OCT|2026", "Good", "Good", 3));

        var (columns, rows) = AiResultFlattener.FlattenAnalyticsRows(tool.ExtractRows(dto));

        Assert.Contains("Material Number", columns);
        Assert.Equal(2, rows.Count);
        Assert.Equal("40066504", rows[0]["Material Number"]);
        Assert.Equal("HIT CIK 400ML", rows[0]["Material"]);
        Assert.Equal("A-01-01", rows[1]["Location"]);
        Assert.Equal("75", rows[1]["Location Free Boxes"]);
        Assert.Contains("Materials=2", tool.ExtraContext!(dto));
    }

    [Fact]
    public void LocationLookup_ForAnEmptyLocation_StillReturnsTheLocationRow()
    {
        var tool = AnalyticsToolCatalog.Tools.Single(t => t.Name == "LocationLookup");

        var (_, rows) = AiResultFlattener.FlattenAnalyticsRows(tool.ExtractRows(Position()));

        Assert.Single(rows);
        Assert.Equal("A-01-01", rows[0]["Location"]);
        Assert.Equal("", rows[0]["Material"]);
    }

    [Fact]
    public void TheStockReportDescriptions_TellTheModelTheyAnswerWhereIsMaterialX()
    {
        var all = AiTargetCatalog.All.ToDictionary(t => t.Name);

        Assert.Contains("where is material", all["CurrentStock"].Description, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unfiltered", all["CurrentStock"].Description, StringComparison.OrdinalIgnoreCase);
    }
}
