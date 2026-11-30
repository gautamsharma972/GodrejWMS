namespace GodrejWMS.Application.Features.Productivity;

public enum ProductivityDirection
{
    Inward = 1,
    Outward = 2
}

public enum ProductivityOrderFilter
{
    All = 0,
    /// <summary>Completed over target, or still open and already over target.</summary>
    Late = 1,
    Open = 2,
    Completed = 3
}

/// <summary>A duration in minutes, both round the clock and inside working hours.</summary>
public sealed record DurationDto(double ElapsedMinutes, double WorkingMinutes);

public sealed record ProductivitySettingsDto(
    int ShiftStartMinutes, int ShiftEndMinutes, int WeeklyOffMask, string TimeZoneId, int InwardTargetMinutes, int OutwardTargetMinutes,
    DateTimeOffset? UpdatedAt = null, string? UpdatedByUserName = null);

public sealed record ProductivityKpiDto(
    int Uploaded, int Completed, int Open, int Rejected,
    /// <summary>Orders with nothing to press "Completed" on (nothing allocated, or all taken by a pullout before put-away).</summary>
    int NotRequired, decimal Boxes, decimal CompletedBoxes,
    /// <summary>Completed orders whose turnaround is known (average, median, P90 and target figures use these).</summary>
    int Timed,
    DurationDto? Average, DurationDto? Median, DurationDto? Percentile90, int WithinTarget, int? WithinTargetPercent);

/// <summary>One stage of the turnaround, averaged over the completed orders that have the breakdown.</summary>
public sealed record ProductivityStageDto(string Name, int Orders, double TotalElapsedMinutes, double TotalWorkingMinutes, DurationDto? Average);

public sealed record ProductivityDayDto(DateOnly Date, int Uploaded, int Completed, DurationDto? Average);

public sealed record ProductivityHourDto(int Hour, int Submits, int Completions);

public sealed record ProductivityAgingDto(string Bucket, int Orders, decimal Boxes);

public sealed record PickerProductivityDto(
    string UserName, string FullName, int Orders, int Items, decimal Boxes, int Locations, int ActiveDays, decimal BoxesPerActiveDay,
    DurationDto? AverageResponse, DurationDto? MedianResponse, double? TypicalGapMinutes, int ShortPicks, int SkippedPicks,
    decimal SharePercent, int? WithinTargetPercent);

public sealed record CompleterProductivityDto(
    string UserName, string FullName, string Role, int Orders, decimal Boxes, DurationDto? AverageTat, DurationDto? MedianTat,
    int? WithinTargetPercent, DurationDto? AverageWait, int Rejections);

public sealed record UploaderProductivityDto(string UserName, string FullName, int Uploaded, int Rejected, int RejectedPercent);

public sealed record ProductivityUserDto(string UserName, string FullName);

public sealed record ProductivityWarehouseDto(int Id, string Code);

public sealed record ProductivityAnalysisDto(
    ProductivityDirection Direction, DateOnly From, DateOnly To, ProductivitySettingsDto Settings, int TargetMinutes,
    ProductivityKpiDto Kpis, IReadOnlyList<ProductivityStageDto> Stages, IReadOnlyList<ProductivityDayDto> Days,
    IReadOnlyList<ProductivityHourDto> Hours, IReadOnlyList<ProductivityAgingDto> Aging,
    IReadOnlyList<PickerProductivityDto> Pickers, IReadOnlyList<CompleterProductivityDto> Completers,
    IReadOnlyList<UploaderProductivityDto> Uploaders, IReadOnlyList<ProductivityUserDto> Users,
    IReadOnlyList<ProductivityWarehouseDto> Warehouses);

public sealed record ProductivityOrderDto(
    int Id, string ReferenceNumber, DateTimeOffset UploadedAt, string UploadedBy, string? VehicleNumber, string Status, decimal Boxes,
    int Items, int SubmittedItems, IReadOnlyList<string> Pickers, string? CompletedBy, DateTimeOffset? CompletedAt,
    /// <summary>Upload to Completed; for an open order its age so far.</summary>
    DurationDto? Tat, DurationDto? WaitingToStart, DurationDto? Execution, DurationDto? WaitingToClose, bool? WithinTarget,
    /// <summary>Local (warehouse time zone) texts, so web, app and Excel show the same time.</summary>
    string UploadedLocal, string? CompletedLocal);

public sealed record ProductivityOrdersDto(IReadOnlyList<ProductivityOrderDto> Items, int TotalCount, int PageNumber, int PageSize);

public sealed record ProductivityMaterialDto(long MaterialNumber, string Description, decimal Boxes);

/// <summary>One destination or AOP code. <see cref="PendingBoxes"/>: boxes of orders not yet completed.</summary>
public sealed record ProductivitySliceDto(
    string Name, decimal Boxes, decimal Percent, int Orders, int Materials, decimal PendingBoxes,
    IReadOnlyList<ProductivityMaterialDto> TopMaterials);

public sealed record ProductivityBreakdownDto(decimal TotalBoxes, IReadOnlyList<ProductivitySliceDto> Slices);

public sealed record ProductivityMaterialsDto(
    DateOnly From, DateOnly To, ProductivityBreakdownDto Destinations, ProductivityBreakdownDto AopInward,
    ProductivityBreakdownDto AopOutward,
    /// <summary>Uploaded inward boxes whose material was never saved, so they have no AOP code.</summary>
    decimal UnsavedInwardBoxes);

/// <summary>Pie slices: the largest few and the rest added together as "Others".</summary>
public static class ProductivityPie
{
    public const int TopSlices = 8;
    public const string Others = "Others";

    public static IReadOnlyList<(string Name, decimal Value)> Top(IEnumerable<(string Name, decimal Value)> values, int top = TopSlices)
    {
        var ordered = values.Where(v => v.Value > 0).OrderByDescending(v => v.Value).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (ordered.Count <= top) return ordered;
        var result = ordered.Take(top).ToList();
        result.Add((Others, ordered.Skip(top).Sum(v => v.Value)));
        return result;
    }
}

public static class ProductivityText
{
    /// <summary>"45m", "3h 20m", "2d 4h".</summary>
    public static string Duration(double? minutes)
    {
        if (minutes is null) return "-";
        if (minutes.Value is > 0 and < 1) return $"{Math.Max(1, (long)Math.Round(minutes.Value * 60))}s";
        var total = (long)Math.Round(minutes.Value);
        if (total < 60) return $"{total}m";
        if (total < 24 * 60) return $"{total / 60}h {total % 60}m";
        return $"{total / 1440}d {total % 1440 / 60}h";
    }
}
