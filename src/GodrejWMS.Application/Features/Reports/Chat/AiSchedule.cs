namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>Schedule maths for Nexa's scheduled reports. Days are a bit mask (bit 0 = Monday ... bit 6 = Sunday); times are minutes after midnight in a given time zone.</summary>
public static class AiSchedule
{
    public const int EveryDay = 0b1111111;
    public const int Weekdays = 0b0011111;

    private static readonly string[] Names = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    /// <summary>"daily", "weekdays", "weekends" or a list like "mon,wed,fri" (also full names). Null when it cannot be understood.</summary>
    public static int? ParseDays(string? text)
    {
        var t = text?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(t)) return null;
        if (t is "daily" or "everyday" or "every day") return EveryDay;
        if (t is "weekdays" or "weekday" or "monday to friday") return Weekdays;
        if (t is "weekends" or "weekend") return 0b1100000;
        var mask = 0;
        foreach (var part in t.Split([',', ' ', '/', '&'], StringSplitOptions.RemoveEmptyEntries))
        {
            var i = Array.FindIndex(Names, n => part.StartsWith(n));
            if (i < 0) return null;
            mask |= 1 << i;
        }

        return mask == 0 ? null : mask;
    }

    /// <summary>"08:00", "8:30", "8" or "8am" / "5:15 pm" as minutes after midnight; null when unreadable.</summary>
    public static int? ParseTime(string? text)
    {
        var t = text?.Trim().ToLowerInvariant().Replace(" ", "");
        if (string.IsNullOrEmpty(t)) return null;
        var pm = t.EndsWith("pm");
        var am = t.EndsWith("am");
        if (am || pm) t = t[..^2];
        var parts = t.Split(':');
        if (!int.TryParse(parts[0], out var h) || (parts.Length > 1 && !int.TryParse(parts[1], out _))) return null;
        var m = parts.Length > 1 ? int.Parse(parts[1]) : 0;
        if (pm && h is >= 1 and <= 11) h += 12;
        if (am && h == 12) h = 0;
        return h is >= 0 and <= 23 && m is >= 0 and <= 59 ? h * 60 + m : null;
    }

    public static string DescribeDays(int mask) => mask switch
    {
        EveryDay => "every day",
        Weekdays => "every weekday",
        0b1100000 => "every weekend",
        _ => string.Join(", ", Names.Where((_, i) => (mask & (1 << i)) != 0)),
    };

    public static string DescribeTime(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// <summary>The first moment strictly after <paramref name="after"/> that falls on one of the days at the given time of day, in <paramref name="zone"/>.</summary>
    public static DateTimeOffset NextRun(DateTimeOffset after, int daysMask, int timeMinutes, TimeZoneInfo zone)
    {
        if ((daysMask & EveryDay) == 0) throw new ArgumentException("At least one day is needed.");
        var local = TimeZoneInfo.ConvertTime(after, zone);
        for (var add = 0; add <= 8; add++)
        {
            var date = local.Date.AddDays(add);
            var bit = ((int)date.DayOfWeek + 6) % 7;           // Monday = 0
            if ((daysMask & (1 << bit)) == 0) continue;
            var candidate = new DateTimeOffset(date.AddMinutes(timeMinutes), zone.GetUtcOffset(date.AddMinutes(timeMinutes)));
            if (candidate > after) return candidate;
        }

        throw new InvalidOperationException("No next run found.");
    }
}
