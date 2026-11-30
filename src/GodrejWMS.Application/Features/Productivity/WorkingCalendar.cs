using GodrejWMS.Domain.Entities;

namespace GodrejWMS.Application.Features.Productivity;

/// <summary>Turns two instants into the minutes of working time between them: only the shift counts, and no shift starts on a
/// weekly off. Also gives the local date and hour of an instant, so every figure uses the warehouse's time zone and not the
/// server's.</summary>
public sealed class WorkingCalendar
{
    private readonly int _startMinutes;
    private readonly int _lengthMinutes;
    private readonly int _weeklyOffMask;

    public WorkingCalendar(int shiftStartMinutes, int shiftEndMinutes, int weeklyOffMask, string timeZoneId)
    {
        _startMinutes = shiftStartMinutes;
        // An end at or before the start runs past midnight (equal = round the clock).
        _lengthMinutes = shiftEndMinutes > shiftStartMinutes ? shiftEndMinutes - shiftStartMinutes : 24 * 60 - shiftStartMinutes + shiftEndMinutes;
        _weeklyOffMask = weeklyOffMask;
        Zone = FindZone(timeZoneId);
    }

    public static WorkingCalendar From(ProductivitySettings s) => new(s.ShiftStartMinutes, s.ShiftEndMinutes, s.WeeklyOffMask, s.TimeZoneId);

    public TimeZoneInfo Zone { get; }

    public static TimeZoneInfo FindZone(string timeZoneId) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var zone) ? zone : TimeZoneInfo.Utc;

    public DateTimeOffset ToLocal(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Zone);

    public DateOnly LocalDate(DateTimeOffset instant) => DateOnly.FromDateTime(ToLocal(instant).DateTime);

    /// <summary>The instant (in UTC) at which a local calendar day begins.</summary>
    public DateTimeOffset StartOfDayUtc(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        while (Zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Zone), TimeSpan.Zero);
    }

    /// <summary>The report period: the last 30 days including today unless the user chose dates; both ends inclusive local days.</summary>
    public (DateOnly From, DateOnly To, DateTimeOffset StartUtc, DateTimeOffset EndUtc) Period(DateTimeOffset now, DateOnly? from, DateOnly? to)
    {
        var end = to ?? LocalDate(now);
        var start = from ?? end.AddDays(-29);
        if (start > end) throw new InvalidOperationException("From date cannot be after To date.");
        return (start, end, StartOfDayUtc(start), StartOfDayUtc(end.AddDays(1)));
    }

    public double WorkingMinutes(DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from) return 0;
        var localFrom = ToLocal(from).DateTime;
        var localTo = ToLocal(to).DateTime;
        var total = 0d;
        // The day before is included for a shift that runs past midnight.
        for (var day = localFrom.Date.AddDays(-1); day <= localTo.Date; day = day.AddDays(1))
        {
            if ((_weeklyOffMask & (1 << (int)day.DayOfWeek)) != 0) continue;
            var shiftStart = day.AddMinutes(_startMinutes);
            var shiftEnd = shiftStart.AddMinutes(_lengthMinutes);
            var overlapStart = localFrom > shiftStart ? localFrom : shiftStart;
            var overlapEnd = localTo < shiftEnd ? localTo : shiftEnd;
            if (overlapEnd > overlapStart) total += (overlapEnd - overlapStart).TotalMinutes;
        }

        return total;
    }
}
