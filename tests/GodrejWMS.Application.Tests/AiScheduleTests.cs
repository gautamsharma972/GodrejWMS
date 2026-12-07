using GodrejWMS.Application.Features.Reports.Chat;
using Xunit;

namespace GodrejWMS.Application.Tests;

public class AiScheduleTests
{
    private static readonly TimeZoneInfo Ist = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");

    [Theory]
    [InlineData("daily", AiSchedule.EveryDay)]
    [InlineData("Weekdays", AiSchedule.Weekdays)]
    [InlineData("weekends", 0b1100000)]
    [InlineData("mon, wed, fri", 0b0010101)]
    [InlineData("Monday/Thursday", 0b0001001)]
    public void Days_AreParsed(string text, int expected) => Assert.Equal(expected, AiSchedule.ParseDays(text));

    [Theory]
    [InlineData("")]
    [InlineData("whenever")]
    [InlineData("mon, blorp")]
    public void UnreadableDays_ReturnNull(string text) => Assert.Null(AiSchedule.ParseDays(text));

    [Theory]
    [InlineData("08:00", 480)]
    [InlineData("8", 480)]
    [InlineData("8:30", 510)]
    [InlineData("5pm", 1020)]
    [InlineData("5:15 PM", 1035)]
    [InlineData("12am", 0)]
    [InlineData("12pm", 720)]
    public void Times_AreParsed(string text, int expected) => Assert.Equal(expected, AiSchedule.ParseTime(text));

    [Theory]
    [InlineData("25:00")]
    [InlineData("8:75")]
    [InlineData("soon")]
    [InlineData(null)]
    public void UnreadableTimes_ReturnNull(string? text) => Assert.Null(AiSchedule.ParseTime(text));

    [Fact]
    public void NextRun_IsTodayIfTheTimeIsStillAhead_ElseTheNextAllowedDay()
    {
        // Wed 2 Dec 2026, 07:00 IST = 01:30 UTC; the schedule is weekdays at 08:00 IST.
        var before = new DateTimeOffset(2026, 12, 2, 1, 30, 0, TimeSpan.Zero);
        var today = AiSchedule.NextRun(before, AiSchedule.Weekdays, 480, Ist);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(5.5)), today);

        // After today's run time it moves to Thursday.
        var after = AiSchedule.NextRun(today, AiSchedule.Weekdays, 480, Ist);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.FromHours(5.5)), after);
    }

    [Fact]
    public void NextRun_SkipsTheWeekendForAWeekdaySchedule()
    {
        // Fri 4 Dec 2026 09:00 IST, after the 08:00 run -> next is Monday 7 Dec.
        var friday = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.FromHours(5.5));

        Assert.Equal(new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.FromHours(5.5)), AiSchedule.NextRun(friday, AiSchedule.Weekdays, 480, Ist));
    }

    [Fact]
    public void NextRun_WithOneDayAWeek_FindsItWithinAWeek()
    {
        var wednesday = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(5.5));

        // Wednesday-only at 08:00: today's slot has passed, so it is next Wednesday.
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.FromHours(5.5)), AiSchedule.NextRun(wednesday, 0b0000100, 480, Ist));
    }

    [Fact]
    public void Describe_ReadsNaturally()
    {
        Assert.Equal("every weekday", AiSchedule.DescribeDays(AiSchedule.Weekdays));
        Assert.Equal("mon, wed", AiSchedule.DescribeDays(0b0000101));
        Assert.Equal("08:05", AiSchedule.DescribeTime(485));
    }
}
