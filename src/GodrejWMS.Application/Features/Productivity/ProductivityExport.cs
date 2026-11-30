using GodrejWMS.Application.Common.Interfaces;

namespace GodrejWMS.Application.Features.Productivity;

/// <summary>The Excel workbook of the analysis exactly as filtered on screen. Durations are in hours.</summary>
public static class ProductivityExport
{
    private static object? Hours(double? minutes) => minutes is null ? null : Math.Round((decimal)minutes.Value / 60, 2);

    private static object? Elapsed(DurationDto? d) => Hours(d?.ElapsedMinutes);

    private static object? Working(DurationDto? d) => Hours(d?.WorkingMinutes);

    private static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    public static IReadOnlyList<ExcelSheet> Build(
        ProductivityAnalysisDto a, IReadOnlyList<ProductivityOrderDto> orders, ProductivityMaterialsDto materials,
        string warehouseText, string userText)
    {
        var button = a.Direction == ProductivityDirection.Inward ? "Unloading Completed" : "Loading Completed";
        var k = a.Kpis;
        var off = Enumerable.Range(0, 7).Where(d => (a.Settings.WeeklyOffMask & (1 << d)) != 0).Select(d => ((DayOfWeek)d).ToString()).ToList();
        List<IReadOnlyList<object?>> summary =
        [
            ["Report", $"{a.Direction} productivity - upload to {button}"],
            ["Period (upload date)", $"{a.From:dd MMM yyyy} to {a.To:dd MMM yyyy}"],
            ["Warehouse", warehouseText],
            ["User", userText],
            ["Working shift", $"{Clock(a.Settings.ShiftStartMinutes)} - {Clock(a.Settings.ShiftEndMinutes)} ({a.Settings.TimeZoneId})"],
            ["Weekly off", off.Count == 0 ? "None" : string.Join(", ", off)],
            ["Target (working hours)", Hours(a.TargetMinutes)],
            ["Orders uploaded", k.Uploaded],
            ["Completed", k.Completed],
            ["Open", k.Open],
            ["Rejected", k.Rejected],
            ["Nothing to complete", k.NotRequired],
            ["Boxes (not rejected)", k.Boxes],
            ["Completed boxes", k.CompletedBoxes],
            ["Average TAT - elapsed hours", Elapsed(k.Average)],
            ["Average TAT - working hours", Working(k.Average)],
            ["Median TAT - elapsed hours", Elapsed(k.Median)],
            ["Median TAT - working hours", Working(k.Median)],
            ["90% finished within - elapsed hours", Elapsed(k.Percentile90)],
            ["90% finished within - working hours", Working(k.Percentile90)],
            ["Within target", k.WithinTarget],
            ["Within target %", k.WithinTargetPercent]
        ];
        foreach (var stage in a.Stages)
        {
            summary.Add([$"Stage '{stage.Name}' - average elapsed hours", Elapsed(stage.Average)]);
            summary.Add([$"Stage '{stage.Name}' - average working hours", Working(stage.Average)]);
        }

        ExcelSheet Breakdown(string sheet, string label, ProductivityBreakdownDto data) => new(
            sheet, [label, "Boxes", "Share %", "Orders", "Materials", "Boxes not yet completed"],
            data.Slices.Select(s => (IReadOnlyList<object?>)[s.Name, s.Boxes, s.Percent, s.Orders, s.Materials, s.PendingBoxes]).ToList());

        IEnumerable<IReadOnlyList<object?>> Materials(string type, ProductivityBreakdownDto data) =>
            data.Slices.SelectMany(s => s.TopMaterials.Select(m =>
                (IReadOnlyList<object?>)[type, s.Name, m.MaterialNumber.ToString(), m.Description, m.Boxes]));

        return
        [
            new("Summary", ["Measure", "Value"], summary),
            new("Pickers",
                ["User", "Login", "Orders", "Lines / picks", "Boxes", "Locations", "Active days", "Boxes per active day",
                    "Avg upload to submit (elapsed h)", "Avg upload to submit (working h)", "Median upload to submit (working h)",
                    "Typical gap between submits (min, estimate)", "Short picks", "Skipped picks", "Share of boxes %", "Orders within target %"],
                a.Pickers.Select(p => (IReadOnlyList<object?>)[p.FullName, p.UserName, p.Orders, p.Items, p.Boxes, p.Locations, p.ActiveDays,
                    p.BoxesPerActiveDay, Elapsed(p.AverageResponse), Working(p.AverageResponse), Working(p.MedianResponse),
                    p.TypicalGapMinutes is { } gap ? Math.Round(gap, 1) : null, p.ShortPicks, p.SkippedPicks, p.SharePercent, p.WithinTargetPercent]).ToList()),
            new("Completed By",
                ["User", "Login", "Role", "Orders closed", "Boxes", "Avg TAT (elapsed h)", "Avg TAT (working h)", "Median TAT (working h)",
                    "Within target %", "Avg wait to close (working h)", "Rejections"],
                a.Completers.Select(c => (IReadOnlyList<object?>)[c.FullName, c.UserName, c.Role, c.Orders, c.Boxes, Elapsed(c.AverageTat),
                    Working(c.AverageTat), Working(c.MedianTat), c.WithinTargetPercent, Working(c.AverageWait), c.Rejections]).ToList()),
            new("Uploaders", ["User", "Login", "Uploaded", "Rejected", "Rejected %"],
                a.Uploaders.Select(u => (IReadOnlyList<object?>)[u.FullName, u.UserName, u.Uploaded, u.Rejected, u.RejectedPercent]).ToList()),
            new("Orders",
                ["Reference", "Vehicle", "Uploaded", "Uploaded by", "Status", "Boxes", "Lines / picks", "Submitted", "Submitted by",
                    "Completed by", "Completed", "TAT or age (elapsed h)", "TAT or age (working h)", "Waiting to start (working h)",
                    "Execution (working h)", "Waiting to close (working h)", "Within target"],
                orders.Select(o => (IReadOnlyList<object?>)[o.ReferenceNumber, o.VehicleNumber, o.UploadedLocal, o.UploadedBy, o.Status, o.Boxes,
                    o.Items, o.SubmittedItems, string.Join(", ", o.Pickers), o.CompletedBy, o.CompletedLocal, Elapsed(o.Tat), Working(o.Tat),
                    Working(o.WaitingToStart), Working(o.Execution), Working(o.WaitingToClose),
                    o.WithinTarget is null ? null : o.WithinTarget.Value ? "Yes" : "No"]).ToList()),
            Breakdown("Destinations", "Destination", materials.Destinations),
            Breakdown("AOP Inward", "AOP Code", materials.AopInward),
            Breakdown("AOP Outward", "AOP Code", materials.AopOutward),
            new("AOP Materials", ["Direction", "AOP Code", "Material", "Description", "Boxes"],
                Materials("Inward", materials.AopInward).Concat(Materials("Outward", materials.AopOutward)).ToList())
        ];
    }
}
