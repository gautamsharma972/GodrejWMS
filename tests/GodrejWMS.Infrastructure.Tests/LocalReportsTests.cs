using System.Text.Json.Nodes;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Infrastructure.Services;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>The reported conversation: a picker's performance, then "show me in the bar as well as pie chart" - which showed stock by location.</summary>
public class LocalReportsTests
{
    private static readonly string[] All = ["PickerProductivity", "CurrentStock", "SkuStock", "RackStock", "StockAgeing", "InventoryAging"];
    private static readonly JsonObject Picker1 = new() { ["report"] = "PickerProductivity", ["search"] = "picker 1" };

    private static ReportRequest? Ask(string text, JsonObject? earlier = null, string[]? mine = null) =>
        LocalReports.Understand(text, earlier, LocalModelTasks.HintedReports(text, mine ?? All), mine ?? All);

    [Theory]
    [InlineData("Show me in the bar as well as pie chart")]
    [InlineData("generate bar chart and pie chart")]
    [InlineData("iska bar aur pie chart banao")]
    public void AChartRequestWithoutASubject_IsAboutWhatWasJustShown(string text)
    {
        var request = Ask(text, Picker1)!;

        Assert.Equal("PickerProductivity", request.Report);
        Assert.Equal("picker 1", request.Args["search"]!.ToString());
        Assert.True(request is { Bar: true, Pie: true });
        Assert.True(LocalReports.NeedsSubject("generate bar chart and pie chart", null, []));
    }

    [Theory]
    [InlineData("Give me performance of picker 1", "PickerProductivity", "picker 1")]
    [InlineData("show the performance of all pickers in bar as well as pie chart", "PickerProductivity", null)]
    [InlineData("Generate a report on the current stock by material.", "SkuStock", null)]
    [InlineData("material wise stock report", "SkuStock", null)]
    [InlineData("pie of stock by rack", "RackStock", null)]
    [InlineData("show boxes per day of all pickers as bar and pie", "PickerProductivity", null)]
    public void ANamedReport_ReplacesTheEarlierSubject(string text, string report, string? search)
    {
        var request = Ask(text, new JsonObject { ["report"] = "CurrentStock" })!;

        Assert.Equal(report, request.Report);
        Assert.Equal(search, request.Args["search"]?.ToString());
    }

    [Fact]
    public void AllPickers_DropsThePersonOfTheEarlierReport() => Assert.Null(Ask("now show all of them as a pie", Picker1)!.Args["search"]);

    [Fact]
    public void ExportThis_KeepsTheSubject()
    {
        var request = Ask("export this to excel", new JsonObject { ["report"] = "SkuStock" })!;

        Assert.Equal("SkuStock", request.Report);
        Assert.True(request.Export);
    }

    [Theory]
    [InlineData("Where is material 40063613?")]
    [InlineData("schedule the stock by rack report daily at 8")]
    [InlineData("which rack has the most boxes")]
    public void OtherQuestions_AreLeftAlone(string text) => Assert.Null(Ask(text, Picker1));

    [Fact]
    public void Performance_IsNotOffered_WithoutAccess() => Assert.NotEqual("PickerProductivity", Ask("performance of picker 1 as a bar chart", Picker1, ["CurrentStock"])?.Report);

    [Fact]
    public void Profile_UsesTheShareOfEveryone_AndTheRank()
    {
        static JsonObject Row(string user, string name, int boxes, string share) => new() { ["User Name"] = user, ["Full Name"] = name, ["Boxes"] = boxes.ToString(), ["Orders"] = "32", ["Share Percent"] = share, ["Skipped Picks"] = "83" };
        JsonObject[] rows = [Row("supervisor1@x", "Warehouse Supervisor", 15420, "25.6"), Row("picker1@x", "Picker 1", 12466, "20.7"), Row("picker12@x", "picker12", 10, "0.1")];

        var text = LocalReports.Profile(rows, "picker 1", null)!;

        Assert.Contains("number **2** of 3", text);
        Assert.Contains("**20.7%** of all boxes", text);
        Assert.Contains("skipped picks: 83", text);
        Assert.Null(LocalReports.Profile(rows, "picker 9", null));
    }

    [Fact]
    public void ChartText_ComesFromTheDrawnPoints_AndDoesNotCountOthersAsAnItem()
    {
        var text = LocalReports.ChartText("Stock", "Quantity", [new("A", 60), new("B", 30), new("Others (8)", 10)], 10, 100, false, null, null);

        Assert.Contains("top 2 of 10", text);
        Assert.Contains("A: **60** boxes (60%)", text);
        Assert.DoesNotContain("Others", text);
        Assert.False(LocalReports.AddsUp("Boxes Per Active Day"));
    }

    [Fact]
    public void FastestPicker_GivesBothMeasures_WithTheirVolume()
    {
        Assert.True(Ask("Who is the fastest picker?")!.Ranking);
        static JsonObject Row(string name, string perDay, string response, string orders) => new() { ["Full Name"] = name, ["Boxes"] = "170", ["Orders"] = orders, ["Boxes Per Active Day"] = perDay, ["Average Response"] = response };

        var text = LocalReports.Ranking([Row("Asha", "2493.2", "4h 39m (working 3h 39m)", "32"), Row("Ravi", "85", "2h 59m (working 2h 59m)", "3")], worst: false, null)!;

        Assert.Contains("**Most boxes per active day**\n1. Asha: **2,493.2**", text);
        Assert.Contains("**Shortest average response time**\n1. Ravi: **2h 59m** (170 boxes, 3 orders)", text);
    }

    [Fact]
    public void ChartText_OfDays_NamesTheBusiest()
    {
        var text = LocalReports.ChartText("Outward by day", "Requested", [new("2026-11-02", 10), new("2026-11-03", 90)], 2, null, false, null, null);

        Assert.Contains("Busiest days:\n- 3 Nov 2026: **90**", text);
    }

    [Fact]
    public void AMadeUpPercentage_IsNoticed()
    {
        Assert.Equal(["48.2%"], LocalModelTasks.UnknownFigures("83 skipped picks, 48.2% of the work", "Skipped 83, share 20.7"));
        Assert.Empty(LocalModelTasks.UnknownFigures("20.7% of the boxes", "Skipped 83, share 20.7"));
    }
}
