namespace GodrejWMS.Application.Common;

/// <summary>"Today" for the same-day duplicate checks is the Indian Standard Time calendar day (UTC+5:30, no daylight saving),
/// not the UTC day: a truck at 01:00 and again at 07:00 IST is the same day; 23:50 and 00:10 IST are two days.</summary>
public static class IstDay
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(5.5);

    /// <summary>The start and end (exclusive) of the IST day containing <paramref name="utcNow"/>, as UTC instants.</summary>
    public static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) RangeUtc(DateTimeOffset utcNow)
    {
        var local = utcNow.ToOffset(Offset);
        var start = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, Offset);
        return (start.ToUniversalTime(), start.AddDays(1).ToUniversalTime());
    }
}
