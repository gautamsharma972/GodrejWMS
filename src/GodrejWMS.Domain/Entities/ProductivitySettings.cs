namespace GodrejWMS.Domain.Entities;

/// <summary>The one row of settings behind the Productivity Analysis: the working shift used for "working hours" turnaround
/// times and the target turnaround of Inward and Outward. Reporting only - no workflow reads it.</summary>
public class ProductivitySettings
{
    public const int SingleRowId = 1;

    public int Id { get; set; } = SingleRowId;

    /// <summary>Shift start as minutes after midnight (local time of <see cref="TimeZoneId"/>).</summary>
    public int ShiftStartMinutes { get; set; } = 9 * 60;

    /// <summary>Shift end as minutes after midnight. An end at or before the start means the shift runs past midnight.</summary>
    public int ShiftEndMinutes { get; set; } = 18 * 60;

    /// <summary>Bit per <see cref="DayOfWeek"/> (Sunday = 1, Monday = 2 ...) on which no shift starts.</summary>
    public int WeeklyOffMask { get; set; } = 1;

    public string TimeZoneId { get; set; } = "Asia/Kolkata";

    /// <summary>Target working minutes from upload to "Unloading Completed".</summary>
    public int InwardTargetMinutes { get; set; } = 4 * 60;

    /// <summary>Target working minutes from upload to "Loading Completed".</summary>
    public int OutwardTargetMinutes { get; set; } = 4 * 60;

    public DateTimeOffset? UpdatedAt { get; set; }

    public string? UpdatedByUserName { get; set; }
}
