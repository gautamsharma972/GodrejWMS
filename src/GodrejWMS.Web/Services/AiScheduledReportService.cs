using System.Text.Json;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Core;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Identity;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GodrejWMS.Web.Services;

/// <summary>Holds the user a background job is acting as. Empty during normal requests (the signed-in user is used).</summary>
public sealed class AmbientUser
{
    public ICurrentUserService? User { get; set; }
}

/// <summary>Every minute: runs the scheduled reports that are due, AS THE USER WHO CREATED THEM (their roles, permissions and warehouse scope), and sends
/// a few proactive alerts. Nothing runs unless the organization has Ask Nexa switched on. Scheduled reports call no AI model, so they cost nothing.</summary>
public sealed class AiScheduledReportService(IServiceScopeFactory scopes, IRealtimeNotificationService notifications, IOptions<AiOptions> options,
    ILogger<AiScheduledReportService> logger) : BackgroundService
{
    private const int MaxStoredRows = 200;
    private static readonly string[] AlertAudience = ["Superadmin", "Head Supervisor", "Supervisor"];
    private readonly Dictionary<string, DateOnly> _alertSentOn = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                if (await AiEnabledAsync(stoppingToken))
                {
                    await RunDueReportsAsync(stoppingToken);
                    await EvaluateAlertsAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogWarning(ex, "The scheduled-report job hit a problem; it will try again."); }
        }
        while (await NextTickAsync(timer, stoppingToken));
    }

    private async Task<bool> AiEnabledAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IApplicationDbContextFactory>().CreateDbContextAsync(ct);
        return await db.OrganizationSettings.AsNoTracking().AnyAsync(s => s.AiChatEnabled, ct);
    }

    // ---------------- scheduled reports ----------------

    private async Task RunDueReportsAsync(CancellationToken ct)
    {
        List<int> dueIds;
        await using (var scope = scopes.CreateAsyncScope())
        {
            await using var db = await scope.ServiceProvider.GetRequiredService<IApplicationDbContextFactory>().CreateDbContextAsync(ct);
            var now = DateTimeOffset.UtcNow;
            dueIds = await db.AiScheduledReports.AsNoTracking().Where(x => x.IsActive && x.NextRunAt <= now).OrderBy(x => x.NextRunAt).Select(x => x.Id).Take(25).ToListAsync(ct);
        }

        foreach (var id in dueIds)
        {
            try { await RunOneAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Scheduled report {Id} failed unexpectedly", id); }
        }
    }

    private async Task RunOneAsync(int reportId, CancellationToken ct)
    {
        // 1. Look the user up in a plain system scope (the impersonated scope below must be the FIRST thing to create its database context).
        AiScheduledReport report;
        string? userName = null;
        bool active;
        string[] roles;
        await using (var lookup = scopes.CreateAsyncScope())
        {
            lookup.ServiceProvider.GetRequiredService<AmbientUser>().User = SystemUser.Instance;
            var db = lookup.ServiceProvider.GetRequiredService<AppDbContext>();
            report = await db.AiScheduledReports.FirstOrDefaultAsync(x => x.Id == reportId, ct) ?? throw new InvalidOperationException("Schedule vanished.");
            var users = lookup.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByIdAsync(report.UserId);
            active = user is { IsActive: true };
            userName = user?.UserName;
            roles = user is null ? [] : [.. await users.GetRolesAsync(user)];
        }

        var zone = TimeZoneInfo.Utc;
        string? error = null;
        int total = 0;
        string? json = null;

        if (!active)
        {
            error = "The account is no longer active, so this schedule was switched off.";
        }
        else
        {
            // 2. Run the report in a scope that acts as that user: their roles, their permissions, their warehouse scope.
            await using var run = scopes.CreateAsyncScope();
            run.ServiceProvider.GetRequiredService<AmbientUser>().User = new ScheduledUser(report.UserId, userName, roles);
            zone = run.ServiceProvider.GetRequiredService<IAiScheduleClock>().Zone;
            try
            {
                var permissions = run.ServiceProvider.GetRequiredService<IPermissionService>();
                if (!await permissions.HasPermissionAsync(PermissionKeys.Ai.Chat, ct)) throw new UnauthorizedAccessException("You no longer have access to Ask Nexa.");
                var allowed = await AiReportRunner.AllowedTargetsAsync(permissions, ct);
                if (!allowed.Any(t => t.Name.Equals(report.Target, StringComparison.OrdinalIgnoreCase))) throw new UnauthorizedAccessException($"The report '{report.Target}' is no longer available to you.");

                var from = report.RangeDays is { } d ? DateTimeOffset.UtcNow.AddDays(-d) : (DateTimeOffset?)null;
                var result = await AiReportRunner.RunAsync(run.ServiceProvider.GetRequiredService<ISender>(), report.Target, new ReportFilter(Search: report.Search, From: from), 500, ct);
                total = result.TotalCount;
                json = JsonSerializer.Serialize(new
                {
                    columns = result.Columns,
                    rows = result.Rows.Take(MaxStoredRows).Select(r => result.Columns.Select(c => r.GetValueOrDefault(c) ?? "").ToList()),
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = ex.Message.Length > 900 ? ex.Message[..900] : ex.Message;
            }
        }

        // 3. Save the outcome and schedule the next run (system scope).
        var now = DateTimeOffset.UtcNow;
        await using (var save = scopes.CreateAsyncScope())
        {
            save.ServiceProvider.GetRequiredService<AmbientUser>().User = SystemUser.Instance;
            var db = save.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.AiScheduledReports.FirstAsync(x => x.Id == reportId, ct);
            row.LastRunAt = now;
            row.NextRunAt = AiSchedule.NextRun(now, row.DaysMask, row.TimeMinutes, zone == TimeZoneInfo.Utc ? save.ServiceProvider.GetRequiredService<IAiScheduleClock>().Zone : zone);
            if (!active) row.IsActive = false;
            db.AiScheduledRuns.Add(new AiScheduledRun { AiScheduledReportId = reportId, UserId = report.UserId, RanAt = now, Success = error is null, Error = error, TotalRows = total, ResultJson = json });
            await db.SaveChangesAsync(ct);
        }

        try
        {
            await notifications.PublishAsync(new RealtimeNotification(Guid.NewGuid(),
                error is null ? "Scheduled report ready" : "Scheduled report could not run",
                error is null ? $"{report.Title}: {total:N0} row(s)." : $"{report.Title}: {error}", error is null ? "info" : "warning",
                "/scheduled-reports", now, RecipientUserId: report.UserId), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogDebug(ex, "Could not notify about scheduled report {Id}", reportId); }
    }

    // ---------------- proactive alerts ----------------

    /// <summary>Two simple rules, each announced at most once a day: a put-away, or a pullout, waiting too long.</summary>
    private async Task EvaluateAlertsAsync(CancellationToken ct)
    {
        var ai = options.Value;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AmbientUser>().User = SystemUser.Instance;
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (ai.AlertPutawayHours > 0 && NotSentToday("putaway", today))
        {
            var cutoff = DateTimeOffset.UtcNow.AddHours(-ai.AlertPutawayHours);
            var waiting = await db.InwardTransactions.AsNoTracking()
                .CountAsync(t => !t.IsRejected && t.CreatedAt < cutoff && t.Lines.SelectMany(l => l.Putaways).Any(x => x.QuantityBoxes > 0 && !x.IsConfirmed), ct);
            if (waiting > 0)
            {
                _alertSentOn["putaway"] = today;
                await Alert("Put-aways waiting", $"{waiting} inward (GRN) put-away{(waiting == 1 ? " has" : "s have")} been waiting more than {ai.AlertPutawayHours} hours for confirmation.", "/inward/history", ct);
            }
        }

        if (ai.AlertPulloutHours > 0 && NotSentToday("pullout", today))
        {
            var cutoff = DateTimeOffset.UtcNow.AddHours(-ai.AlertPulloutHours);
            var waiting = await db.PulloutTransactions.AsNoTracking().CountAsync(t => !t.IsRejected && !t.IsConfirmed && t.CreatedAt < cutoff, ct);
            if (waiting > 0)
            {
                _alertSentOn["pullout"] = today;
                await Alert("Pullouts waiting", $"{waiting} pullout{(waiting == 1 ? " has" : "s have")} been waiting more than {ai.AlertPulloutHours} hours for confirmation.", "/pullout/history", ct);
            }
        }
    }

    private bool NotSentToday(string key, DateOnly today) => !_alertSentOn.TryGetValue(key, out var sent) || sent != today;

    private Task Alert(string title, string message, string url, CancellationToken ct) =>
        notifications.PublishAsync(new RealtimeNotification(Guid.NewGuid(), title, message + " Ask Nexa for details.", "warning", url, DateTimeOffset.UtcNow, AudienceRoles: AlertAudience), ct);

    private static async Task<bool> NextTickAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return false; }
    }

    private sealed class ScheduledUser(string userId, string? userName, IReadOnlyList<string> roles) : ICurrentUserService
    {
        public string? UserId => userId;
        public string? UserName => userName;
        public bool IsInRole(string role) => roles.Contains(role, StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<string> Roles => roles;
    }

    /// <summary>For looking a user up and saving bookkeeping rows: sees everything, and is never used to run a report.</summary>
    private sealed class SystemUser : ICurrentUserService
    {
        public static readonly SystemUser Instance = new();
        public string? UserId => null;
        public string? UserName => "system";
        public bool IsInRole(string role) => role == "Superadmin";
        public IReadOnlyList<string> Roles => ["Superadmin"];
    }
}
