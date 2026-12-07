using System.Text.Json;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Chat;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

public class AiScheduledReportStepTests
{
    private sealed class Perms(params string[] granted) : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(granted.Contains(permissionKey));
    }

    private sealed class Me : ICurrentUserService
    {
        public string? UserId => "u1";
        public string? UserName => "picker1";
        public bool IsInRole(string role) => false;
        public IReadOnlyList<string> Roles => [];
    }

    private sealed class Clock : IDateTimeProvider
    {
        // Wed 2 Dec 2026, 07:00 India time
        public DateTimeOffset UtcNow => new(2026, 12, 2, 1, 30, 0, TimeSpan.Zero);
        public DateOnly Today => new(2026, 12, 2);
    }

    private sealed class Zone : IAiScheduleClock
    {
        public TimeZoneInfo Zone_ { get; } = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
        TimeZoneInfo IAiScheduleClock.Zone => Zone_;
    }

    private static AiStepContext Context(GodrejWMS.Infrastructure.Persistence.AppDbContext db, params string[] granted) =>
        new(null!, db, new Perms(granted), new Me(), new Clock(), new Zone());

    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public async Task Schedule_CreatesTheReport_WithTheNextRunInOrganizationTime()
    {
        var db = TestDbContextFactory.Create();
        var step = AiPlanSteps.Find("schedule_report")!;

        var label = await step.Run(Context(db, PermissionKeys.Menu.ViewReports, PermissionKeys.Ai.Chat),
            Args("""{"title":"Morning pullouts","report":"OutwardTransactions","days":"weekdays","time":"8am","range_days":2}"""), default);

        var saved = await db.AiScheduledReports.SingleAsync();
        Assert.Equal("u1", saved.UserId);
        Assert.Equal("OutwardTransactions", saved.Target);
        Assert.Equal(AiSchedule.Weekdays, saved.DaysMask);
        Assert.Equal(480, saved.TimeMinutes);
        Assert.Equal(2, saved.RangeDays);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(5.5)), saved.NextRunAt);   // today, since 08:00 is still ahead
        Assert.Contains("every weekday at 08:00", label);
    }

    [Fact]
    public async Task Schedule_RefusesAReportTheUserCannotSee_AndBadDaysOrTimes()
    {
        var db = TestDbContextFactory.Create();
        var step = AiPlanSteps.Find("schedule_report")!;
        var picker = Context(db, PermissionKeys.Ai.Chat);   // no Reports access at all

        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(picker, Args("""{"title":"x","report":"OutwardTransactions","days":"daily","time":"8"}"""), default));
        var viewer = Context(db, PermissionKeys.Menu.ViewReports, PermissionKeys.Ai.Chat);
        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(viewer, Args("""{"title":"x","report":"OutwardTransactions","days":"sometimes","time":"8"}"""), default));
        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(viewer, Args("""{"title":"x","report":"OutwardTransactions","days":"daily","time":"99:99"}"""), default));
        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(viewer, Args("""{"title":"x","report":"NoSuchReport","days":"daily","time":"8"}"""), default));
        Assert.Empty(db.AiScheduledReports);
    }

    [Fact]
    public async Task Schedule_IsCappedPerUser_AndTitlesAreUnique()
    {
        var db = TestDbContextFactory.Create();
        var step = AiPlanSteps.Find("schedule_report")!;
        var ctx = Context(db, PermissionKeys.Menu.ViewReports, PermissionKeys.Ai.Chat);
        for (var i = 1; i <= 10; i++)
            await step.Run(ctx, Args($$"""{"title":"r{{i}}","report":"OutwardTransactions","days":"daily","time":"8"}"""), default);

        var capped = await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"title":"r11","report":"OutwardTransactions","days":"daily","time":"8"}"""), default));
        Assert.Contains("10", capped.Message);

        db.AiScheduledReports.Remove(await db.AiScheduledReports.FirstAsync(x => x.Title == "r10"));
        await db.SaveChangesAsync();
        var dup = await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"title":"R1","report":"OutwardTransactions","days":"daily","time":"8"}"""), default));
        Assert.Contains("already", dup.Message);
    }

    [Fact]
    public async Task Cancel_RemovesOnlyTheUsersOwnReport_ByTitle()
    {
        var db = TestDbContextFactory.Create();
        db.AiScheduledReports.AddRange(
            new GodrejWMS.Domain.Entities.AiScheduledReport { UserId = "u1", Title = "Mine", Target = "SkuStock", DaysMask = 127, TimeMinutes = 480 },
            new GodrejWMS.Domain.Entities.AiScheduledReport { UserId = "someone-else", Title = "Mine", Target = "SkuStock", DaysMask = 127, TimeMinutes = 480 });
        await db.SaveChangesAsync();
        var cancel = AiPlanSteps.Find("cancel_scheduled_report")!;

        await cancel.Run(Context(db), Args("""{"title":"mine"}"""), default);

        Assert.Equal(["someone-else"], db.AiScheduledReports.Select(x => x.UserId).ToList());
        await Assert.ThrowsAsync<ArgumentException>(() => cancel.Run(Context(db), Args("""{"title":"mine"}"""), default));   // nothing of theirs left
    }
}
