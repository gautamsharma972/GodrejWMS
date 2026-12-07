using System.Text.Json;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Chat;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Reports.Scheduled;

// A user's scheduled reports. Everything is scoped to the SIGNED-IN user's own rows; nobody can see or change another user's schedule.

public sealed record ScheduledReportDto(int Id, string Title, string Target, string? Search, int? RangeDays, string Days, string Time, bool IsActive,
    DateTimeOffset NextRunAt, DateTimeOffset? LastRunAt);

public sealed record ScheduledRunDto(long Id, DateTimeOffset RanAt, bool Success, string? Error, int TotalRows);

public sealed record ScheduledRunResultDto(long Id, string Title, DateTimeOffset RanAt, bool Success, string? Error, int TotalRows,
    IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);

[RequiresPermission(PermissionKeys.Ai.Chat)]
public sealed record GetMyScheduledReportsQuery : IRequest<IReadOnlyList<ScheduledReportDto>>;

public sealed class GetMyScheduledReportsHandler(IApplicationDbContext db, ICurrentUserService user) : IRequestHandler<GetMyScheduledReportsQuery, IReadOnlyList<ScheduledReportDto>>
{
    public async Task<IReadOnlyList<ScheduledReportDto>> Handle(GetMyScheduledReportsQuery request, CancellationToken cancellationToken)
    {
        var id = user.UserId ?? throw new ForbiddenAccessException("You must be signed in.");
        var rows = await db.AiScheduledReports.AsNoTracking().Where(x => x.UserId == id).OrderBy(x => x.Title).ToListAsync(cancellationToken);
        return [.. rows.Select(x => new ScheduledReportDto(x.Id, x.Title, x.Target, x.Search, x.RangeDays, AiSchedule.DescribeDays(x.DaysMask), AiSchedule.DescribeTime(x.TimeMinutes),
            x.IsActive, x.NextRunAt, x.LastRunAt))];
    }
}

[RequiresPermission(PermissionKeys.Ai.Chat)]
public sealed record GetScheduledRunsQuery(int ReportId, int Take = 10) : IRequest<IReadOnlyList<ScheduledRunDto>>;

public sealed class GetScheduledRunsHandler(IApplicationDbContext db, ICurrentUserService user) : IRequestHandler<GetScheduledRunsQuery, IReadOnlyList<ScheduledRunDto>>
{
    public async Task<IReadOnlyList<ScheduledRunDto>> Handle(GetScheduledRunsQuery request, CancellationToken cancellationToken)
    {
        var id = user.UserId ?? throw new ForbiddenAccessException("You must be signed in.");
        return await db.AiScheduledRuns.AsNoTracking().Where(r => r.AiScheduledReportId == request.ReportId && r.UserId == id)
            .OrderByDescending(r => r.RanAt).Take(Math.Clamp(request.Take, 1, 50))
            .Select(r => new ScheduledRunDto(r.Id, r.RanAt, r.Success, r.Error, r.TotalRows)).ToListAsync(cancellationToken);
    }
}

[RequiresPermission(PermissionKeys.Ai.Chat)]
public sealed record GetScheduledRunQuery(long RunId) : IRequest<ScheduledRunResultDto>;

public sealed class GetScheduledRunHandler(IApplicationDbContext db, ICurrentUserService user) : IRequestHandler<GetScheduledRunQuery, ScheduledRunResultDto>
{
    private sealed record Stored(List<string> Columns, List<List<string>> Rows);

    public async Task<ScheduledRunResultDto> Handle(GetScheduledRunQuery request, CancellationToken cancellationToken)
    {
        var id = user.UserId ?? throw new ForbiddenAccessException("You must be signed in.");
        var run = await db.AiScheduledRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == request.RunId && r.UserId == id, cancellationToken)
            ?? throw new NotFoundException("Scheduled run", request.RunId);
        var title = await db.AiScheduledReports.AsNoTracking().Where(x => x.Id == run.AiScheduledReportId).Select(x => x.Title).FirstOrDefaultAsync(cancellationToken) ?? "Scheduled report";
        var stored = string.IsNullOrEmpty(run.ResultJson) ? null : JsonSerializer.Deserialize<Stored>(run.ResultJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return new ScheduledRunResultDto(run.Id, title, run.RanAt, run.Success, run.Error, run.TotalRows, stored?.Columns ?? [], stored?.Rows.Select(r => (IReadOnlyList<string>)r).ToList() ?? []);
    }
}

[RequiresPermission(PermissionKeys.Ai.Chat)]
public sealed record SetScheduledReportActiveCommand(int Id, bool Active) : IRequest;

public sealed class SetScheduledReportActiveHandler(IApplicationDbContext db, ICurrentUserService user, IDateTimeProvider clock, IAiScheduleClock zone) : IRequestHandler<SetScheduledReportActiveCommand>
{
    public async Task Handle(SetScheduledReportActiveCommand request, CancellationToken cancellationToken)
    {
        var id = user.UserId ?? throw new ForbiddenAccessException("You must be signed in.");
        var report = await db.AiScheduledReports.FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == id, cancellationToken)
            ?? throw new NotFoundException("Scheduled report", request.Id);
        report.IsActive = request.Active;
        if (request.Active) report.NextRunAt = AiSchedule.NextRun(clock.UtcNow, report.DaysMask, report.TimeMinutes, zone.Zone);
        await db.SaveChangesAsync(cancellationToken);
    }
}

[RequiresPermission(PermissionKeys.Ai.Chat)]
public sealed record DeleteScheduledReportCommand(int Id) : IRequest;

public sealed class DeleteScheduledReportHandler(IApplicationDbContext db, ICurrentUserService user) : IRequestHandler<DeleteScheduledReportCommand>
{
    public async Task Handle(DeleteScheduledReportCommand request, CancellationToken cancellationToken)
    {
        var id = user.UserId ?? throw new ForbiddenAccessException("You must be signed in.");
        var report = await db.AiScheduledReports.FirstOrDefaultAsync(x => x.Id == request.Id && x.UserId == id, cancellationToken)
            ?? throw new NotFoundException("Scheduled report", request.Id);
        db.AiScheduledRuns.RemoveRange(db.AiScheduledRuns.Where(r => r.AiScheduledReportId == report.Id));
        db.AiScheduledReports.Remove(report);
        await db.SaveChangesAsync(cancellationToken);
    }
}
