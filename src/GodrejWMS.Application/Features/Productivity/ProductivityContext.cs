using System.Globalization;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;

namespace GodrejWMS.Application.Features.Productivity;

/// <summary>The loaded orders of one request together with the calendar, the target and the user names used to measure them.</summary>
internal sealed class ProductivityContext
{
    private readonly Dictionary<string, UserAccountDto> _byName;

    private ProductivityContext(
        ProductivitySettings settings, WorkingCalendar calendar, DateOnly from, DateOnly to, DateTimeOffset now, int targetMinutes,
        List<OrderTiming> orders, Dictionary<string, UserAccountDto> byName)
    {
        Settings = settings;
        Calendar = calendar;
        From = from;
        To = to;
        Now = now;
        TargetMinutes = targetMinutes;
        Orders = orders;
        _byName = byName;
    }

    public ProductivitySettings Settings { get; }
    public WorkingCalendar Calendar { get; }
    public DateOnly From { get; }
    public DateOnly To { get; }
    public DateTimeOffset Now { get; }
    public int TargetMinutes { get; }
    public List<OrderTiming> Orders { get; }

    public static async Task<ProductivityContext> LoadAsync(
        IApplicationDbContext db, IUserManagementService users, IDateTimeProvider clock, ProductivityDirection direction,
        DateOnly? from, DateOnly? to, int? warehouseId, CancellationToken ct)
    {
        var settings = await ProductivityData.SettingsAsync(db, ct);
        var calendar = WorkingCalendar.From(settings);
        var now = clock.UtcNow;
        var period = calendar.Period(now, from, to);
        var accounts = await users.ListAllUsersAsync(ct);
        var byName = accounts.GroupBy(u => u.Email, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var orders = await ProductivityData.LoadAsync(
            db, direction, period.StartUtc, period.EndUtc, warehouseId, accounts.ToDictionary(u => u.UserId), ct);
        var target = direction == ProductivityDirection.Inward ? settings.InwardTargetMinutes : settings.OutwardTargetMinutes;
        return new ProductivityContext(settings, calendar, period.From, period.To, now, target, orders, byName);
    }

    public static ProductivitySettingsDto ToDto(ProductivitySettings s) => new(
        s.ShiftStartMinutes, s.ShiftEndMinutes, s.WeeklyOffMask, s.TimeZoneId, s.InwardTargetMinutes, s.OutwardTargetMinutes,
        s.UpdatedAt, s.UpdatedByUserName);

    /// <summary>The person's name; two logins sharing one name are told apart by the login.</summary>
    public string FullName(string userName)
    {
        if (!_byName.TryGetValue(userName, out var u) || string.IsNullOrWhiteSpace(u.FullName)) return userName;
        var shared = _byName.Values.Count(other => string.Equals(other.FullName, u.FullName, StringComparison.OrdinalIgnoreCase)) > 1;
        return shared ? $"{u.FullName} ({u.Email})" : u.FullName;
    }

    public bool HasRole(string userName, string role) => _byName.TryGetValue(userName, out var u) && u.Roles.Contains(role, StringComparer.OrdinalIgnoreCase);

    public string Role(string userName) => _byName.TryGetValue(userName, out var u) ? string.Join(", ", u.Roles) : string.Empty;

    public string LocalText(DateTimeOffset instant) => Calendar.ToLocal(instant).ToString("dd MMM yyyy, hh:mm tt", CultureInfo.InvariantCulture);

    public DurationDto Between(DateTimeOffset from, DateTimeOffset to) =>
        new(Math.Max(0, (to - from).TotalMinutes), Calendar.WorkingMinutes(from, to));

    /// <summary>Turnaround of a completed order whose completion time is known.</summary>
    public DurationDto Tat(OrderTiming o) => Between(o.UploadedAt, o.CompletedAt!.Value);

    public bool WithinTarget(OrderTiming o) => Tat(o).WorkingMinutes <= TargetMinutes;

    public (DurationDto Waiting, DurationDto Execution, DurationDto Closing) Stages(OrderTiming o)
    {
        var end = o.CompletedAt!.Value;
        DateTimeOffset Inside(DateTimeOffset t) => t < o.UploadedAt ? o.UploadedAt : t > end ? end : t;
        var first = Inside(o.Work.Min(w => w.At));
        var last = Inside(o.Work.Max(w => w.At));
        return (Between(o.UploadedAt, first), Between(first, last), Between(last, end));
    }

    public DurationDto? Average(IEnumerable<DurationDto> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? null : new DurationDto(list.Average(v => v.ElapsedMinutes), list.Average(v => v.WorkingMinutes));
    }

    public DurationDto? Median(IEnumerable<DurationDto> values)
    {
        var list = values.ToList();
        return list.Count == 0
            ? null
            : new DurationDto(MedianOf(list.Select(v => v.ElapsedMinutes))!.Value, MedianOf(list.Select(v => v.WorkingMinutes))!.Value);
    }

    /// <summary>Nine out of ten orders finished within this time.</summary>
    public DurationDto? Percentile90(IEnumerable<DurationDto> values)
    {
        var list = values.ToList();
        if (list.Count == 0) return null;
        var index = (int)Math.Ceiling(list.Count * 0.9) - 1;
        return new DurationDto(
            list.Select(v => v.ElapsedMinutes).OrderBy(v => v).ElementAt(index),
            list.Select(v => v.WorkingMinutes).OrderBy(v => v).ElementAt(index));
    }

    public static double? MedianOf(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0) return null;
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    public static int? Percent(int part, int whole) => whole == 0 ? null : (int)Math.Floor(part * 100m / whole);
}
