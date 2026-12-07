using FluentValidation;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.PlatformAdmin.AiUsage;

// Everything in this file is for the PLATFORM ADMIN only: [RequiresRole] is enforced by the MediatR pipeline for every caller, and there is
// deliberately no API endpoint for any of it, so no client user (Superadmin included) and no mobile app can reach it.

public sealed record AiBudgetDto(decimal? MonthlyBudgetUsd, int AlertPercent, decimal MonthToDateCostUsd, int? PercentUsed, bool AlertReached, bool Exhausted);
public sealed record AiUsageDayDto(DateOnly Date, int Messages, decimal CostUsd);
public sealed record AiUsageUserDto(string UserName, int Messages, decimal CostUsd, DateTimeOffset LastUsed);
public sealed record AiUsageModelDto(string Feature, string Model, int Calls, decimal CostUsd, long InputTokens, long OutputTokens);

public sealed record AiUsageDashboardDto(
    DateOnly From, DateOnly To, decimal CostUsd, int Messages, int Failed, long InputTokens, long OutputTokens, decimal AverageCostPerMessageUsd,
    AiBudgetDto Budget, IReadOnlyList<AiUsageDayDto> Days, IReadOnlyList<AiUsageUserDto> Users, IReadOnlyList<AiUsageModelDto> Models);

[RequiresRole(KnownRoles.PlatformAdmin)]
public sealed record GetAiUsageDashboardQuery(DateOnly? From = null, DateOnly? To = null) : IRequest<AiUsageDashboardDto>;

public sealed class GetAiUsageDashboardHandler(IApplicationDbContext db, IDateTimeProvider clock) : IRequestHandler<GetAiUsageDashboardQuery, AiUsageDashboardDto>
{
    private const int RowCap = 200_000;

    public async Task<AiUsageDashboardDto> Handle(GetAiUsageDashboardQuery request, CancellationToken cancellationToken)
    {
        var today = clock.Today;
        var from = request.From ?? new DateOnly(today.Year, today.Month, 1);
        var to = request.To ?? today;
        if (to < from) (from, to) = (to, from);
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var rows = await db.AiUsageLogs.AsNoTracking().Where(x => x.OccurredAt >= start && x.OccurredAt < end)
            .OrderBy(x => x.OccurredAt).Take(RowCap)
            .Select(x => new { x.OccurredAt, x.UserName, x.Feature, x.Model, x.CostUsd, x.InputTokens, x.OutputTokens, x.Success })
            .ToListAsync(cancellationToken);

        // One "message" = one chat message (the older ask feature counts its routing call).
        bool IsMessage(string feature) => feature is "chat" or "ask-route" or "scheduled";
        var messages = rows.Where(r => IsMessage(r.Feature)).ToList();
        var cost = rows.Sum(r => r.CostUsd);

        var days = rows.GroupBy(r => DateOnly.FromDateTime(r.OccurredAt.UtcDateTime))
            .Select(g => new AiUsageDayDto(g.Key, g.Count(r => IsMessage(r.Feature)), g.Sum(r => r.CostUsd))).OrderBy(d => d.Date).ToList();
        var users = rows.GroupBy(r => r.UserName ?? "(system)")
            .Select(g => new AiUsageUserDto(g.Key, g.Count(r => IsMessage(r.Feature)), g.Sum(r => r.CostUsd), g.Max(r => r.OccurredAt)))
            .OrderByDescending(u => u.CostUsd).Take(50).ToList();
        var models = rows.GroupBy(r => (r.Feature, r.Model))
            .Select(g => new AiUsageModelDto(g.Key.Feature, g.Key.Model, g.Count(), g.Sum(r => r.CostUsd), g.Sum(r => (long)r.InputTokens), g.Sum(r => (long)r.OutputTokens)))
            .OrderByDescending(m => m.CostUsd).ToList();

        return new AiUsageDashboardDto(from, to, cost, messages.Count, rows.Count(r => !r.Success), rows.Sum(r => (long)r.InputTokens), rows.Sum(r => (long)r.OutputTokens),
            messages.Count == 0 ? 0 : cost / messages.Count, await BudgetAsync(today, cancellationToken), days, users, models);
    }

    private async Task<AiBudgetDto> BudgetAsync(DateOnly today, CancellationToken ct)
    {
        var settings = await db.OrganizationSettings.AsNoTracking().FirstAsync(ct);
        var monthStart = new DateTimeOffset(new DateTime(today.Year, today.Month, 1), TimeSpan.Zero);
        var mtd = await db.AiUsageLogs.AsNoTracking().Where(x => x.OccurredAt >= monthStart).SumAsync(x => (decimal?)x.CostUsd, ct) ?? 0m;
        int? percent = settings.AiMonthlyBudgetUsd is > 0 ? (int)Math.Round(mtd / settings.AiMonthlyBudgetUsd.Value * 100) : null;
        return new AiBudgetDto(settings.AiMonthlyBudgetUsd, settings.AiBudgetAlertPercent, mtd, percent,
            percent is not null && percent >= settings.AiBudgetAlertPercent, percent is >= 100);
    }
}

public sealed record AiActionLogDto(long Id, DateTimeOffset OccurredAt, string? UserName, string Kind, string Action, string Summary, string Outcome, string? Error);

[RequiresRole(KnownRoles.PlatformAdmin)]
public sealed record GetAiActionLogQuery(int Take = 100) : IRequest<IReadOnlyList<AiActionLogDto>>;

public sealed class GetAiActionLogHandler(IApplicationDbContext db) : IRequestHandler<GetAiActionLogQuery, IReadOnlyList<AiActionLogDto>>
{
    public async Task<IReadOnlyList<AiActionLogDto>> Handle(GetAiActionLogQuery request, CancellationToken cancellationToken) =>
        await db.AiActionLogs.AsNoTracking().OrderByDescending(x => x.OccurredAt).Take(Math.Clamp(request.Take, 1, 500))
            .Select(x => new AiActionLogDto(x.Id, x.OccurredAt, x.UserName, x.Kind, x.Action, x.Summary, x.Outcome, x.Error))
            .ToListAsync(cancellationToken);
}

/// <summary>Sets (or clears) the monthly AI budget and the warning level.</summary>
[RequiresRole(KnownRoles.PlatformAdmin)]
public sealed record UpdateAiBudgetCommand(decimal? MonthlyBudgetUsd, int AlertPercent) : IRequest;

public sealed class UpdateAiBudgetValidator : AbstractValidator<UpdateAiBudgetCommand>
{
    public UpdateAiBudgetValidator(ICurrentUserService currentUser)
    {
        RuleFor(x => x).Must(_ => currentUser.IsInRole(KnownRoles.PlatformAdmin)).WithMessage("Only Platform Admin can change the AI budget.");
        RuleFor(x => x.MonthlyBudgetUsd!.Value).GreaterThanOrEqualTo(0).LessThanOrEqualTo(10_000_000).When(x => x.MonthlyBudgetUsd.HasValue);
        RuleFor(x => x.AlertPercent).InclusiveBetween(1, 100);
    }
}

public sealed class UpdateAiBudgetHandler(IApplicationDbContext db) : IRequestHandler<UpdateAiBudgetCommand>
{
    public async Task Handle(UpdateAiBudgetCommand request, CancellationToken cancellationToken)
    {
        var settings = await db.OrganizationSettings.FirstAsync(cancellationToken);
        settings.AiMonthlyBudgetUsd = request.MonthlyBudgetUsd is > 0 ? request.MonthlyBudgetUsd : null;   // 0 or blank = no cap
        settings.AiBudgetAlertPercent = request.AlertPercent;
        await db.SaveChangesAsync(cancellationToken);
    }
}
