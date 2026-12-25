using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Productivity;

/// <summary>Turnaround from order upload to "Unloading Completed" (Inward) / "Loading Completed" (Outward), with the figures per
/// user, for the orders uploaded in the period (default: the last 30 days). <c>PickerRoleOnly</c> leaves everyone without the Pickers role out of the
/// picker figures and makes each share a share of what all pickers picked (used by Nexa; the Productivity screen shows whoever picked).</summary>
[RequiresPermission(PermissionKeys.Reports.Productivity)]
public sealed record GetProductivityAnalysisQuery(
    ProductivityDirection Direction, DateOnly? From = null, DateOnly? To = null, int? WarehouseId = null, string? UserName = null, bool PickerRoleOnly = false)
    : IRequest<ProductivityAnalysisDto>;

/// <summary>The order-wise detail behind the analysis, with the same filters.</summary>
[RequiresPermission(PermissionKeys.Reports.Productivity)]
public sealed record GetProductivityOrdersQuery(
    ProductivityDirection Direction, DateOnly? From = null, DateOnly? To = null, int? WarehouseId = null, string? UserName = null,
    ProductivityOrderFilter Filter = ProductivityOrderFilter.All, int PageNumber = 1, int PageSize = 25)
    : IRequest<ProductivityOrdersDto>;

public sealed class GetProductivityAnalysisHandler(IApplicationDbContext db, IUserManagementService users, IDateTimeProvider clock)
    : IRequestHandler<GetProductivityAnalysisQuery, ProductivityAnalysisDto>
{
    public async Task<ProductivityAnalysisDto> Handle(GetProductivityAnalysisQuery request, CancellationToken cancellationToken)
    {
        var data = await ProductivityContext.LoadAsync(
            db, users, clock, request.Direction, request.From, request.To, request.WarehouseId, cancellationToken);
        var user = string.IsNullOrWhiteSpace(request.UserName) ? null : request.UserName.Trim();
        var orders = user is null ? data.Orders : data.Orders.Where(o => o.Involves(user)).ToList();
        bool Shown(string name) => user is null || OrderTiming.Same(name, user);

        var live = orders.Where(o => o.State != OrderState.Rejected).ToList();
        var completed = orders.Where(o => o.State == OrderState.Completed).ToList();
        var timed = completed.Where(o => o.CompletedAt != null).ToList();
        var within = timed.Count(data.WithinTarget);
        var kpis = new ProductivityKpiDto(
            orders.Count, completed.Count, orders.Count(o => o.State == OrderState.Open), orders.Count(o => o.State == OrderState.Rejected),
            orders.Count(o => o.State == OrderState.NotRequired), live.Sum(o => o.Boxes), completed.Sum(o => o.Boxes), timed.Count,
            data.Average(timed.Select(data.Tat)), data.Median(timed.Select(data.Tat)), data.Percentile90(timed.Select(data.Tat)),
            within, ProductivityContext.Percent(within, timed.Count));

        var staged = timed.Where(o => o.Work.Count > 0).Select(data.Stages).ToList();
        ProductivityStageDto Stage(string name, IReadOnlyList<DurationDto> values) => new(
            name, values.Count, values.Sum(v => v.ElapsedMinutes), values.Sum(v => v.WorkingMinutes), data.Average(values));
        var stages = new[]
        {
            Stage("Waiting to start", staged.Select(s => s.Waiting).ToList()),
            Stage("Execution", staged.Select(s => s.Execution).ToList()),
            Stage("Waiting to close", staged.Select(s => s.Closing).ToList())
        };

        var calendar = data.Calendar;
        var byDay = orders.ToLookup(o => calendar.LocalDate(o.UploadedAt));
        var days = new List<ProductivityDayDto>();
        for (var day = data.From; day <= data.To; day = day.AddDays(1))
        {
            var ofDay = byDay[day].ToList();
            days.Add(new ProductivityDayDto(day, ofDay.Count, ofDay.Count(o => o.State == OrderState.Completed),
                data.Average(ofDay.Where(o => o.State == OrderState.Completed && o.CompletedAt != null).Select(data.Tat))));
        }

        var submitHours = orders.SelectMany(o => o.Work).Where(w => Shown(w.UserName)).ToLookup(w => calendar.ToLocal(w.At).Hour);
        var completionHours = timed.Where(o => Shown(o.CompletedBy ?? string.Empty)).ToLookup(o => calendar.ToLocal(o.CompletedAt!.Value).Hour);
        var hours = Enumerable.Range(0, 24).Select(h => new ProductivityHourDto(h, submitHours[h].Count(), completionHours[h].Count())).ToList();

        var open = orders.Where(o => o.State == OrderState.Open).ToList();
        (string Name, double From, double To)[] buckets =
        [
            ("Under 4 hours", 0, 240), ("4 - 8 hours", 240, 480), ("8 - 24 hours", 480, 1440),
            ("1 - 3 days", 1440, 4320), ("Over 3 days", 4320, double.MaxValue)
        ];
        var aging = buckets.Select(b =>
        {
            var inside = open.Where(o => (data.Now - o.UploadedAt).TotalMinutes is var age && age >= b.From && age < b.To).ToList();
            return new ProductivityAgingDto(b.Name, inside.Count, inside.Sum(o => o.Boxes));
        }).ToList();

        // ---- pickers: each is credited with their own rows / picks only
        bool Counts(string name) => !request.PickerRoleOnly || data.HasRole(name, Pullout.BrandPickers.BrandPickers.PickerRole);
        var work = orders.Where(o => o.State != OrderState.Rejected)
            .SelectMany(o => o.Work.Select(w => (Order: o, Work: w)))
            .Where(x => Shown(x.Work.UserName) && Counts(x.Work.UserName))
            .ToList();
        // For pickers only, one person's share is of everything all pickers did, not just of the orders that person touched.
        var totalSubmitted = (request.PickerRoleOnly ? data.Orders : orders).Where(o => o.State != OrderState.Rejected).SelectMany(o => o.Work)
            .Where(w => Counts(w.UserName)).Sum(w => w.Boxes);
        var pickers = work.GroupBy(x => x.Work.UserName, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var perOrder = g.GroupBy(x => x.Order.Id).Select(o => (Order: o.First().Order, Times: o.Select(x => x.Work.At).OrderBy(t => t).ToList())).ToList();
            var responses = perOrder.Select(o => data.Between(o.Order.UploadedAt, o.Times[0])).ToList();
            var gaps = perOrder.SelectMany(o => o.Times.Zip(o.Times.Skip(1), (a, b) => (b - a).TotalMinutes)).ToList();
            var boxes = g.Sum(x => x.Work.Boxes);
            var activeDays = g.Select(x => calendar.LocalDate(x.Work.At)).Distinct().Count();
            var closed = perOrder.Where(o => o.Order.State == OrderState.Completed && o.Order.CompletedAt != null).Select(o => o.Order).ToList();
            return new PickerProductivityDto(
                g.Key, data.FullName(g.Key), perOrder.Count, g.Count(), boxes, g.Select(x => x.Work.PositionId).Distinct().Count(),
                activeDays, Math.Round(boxes / activeDays, 1), data.Average(responses), data.Median(responses),
                ProductivityContext.MedianOf(gaps), g.Count(x => x.Work.Short), g.Count(x => x.Work.Skipped),
                totalSubmitted <= 0 ? 0 : Math.Round(boxes * 100 / totalSubmitted, 1),
                ProductivityContext.Percent(closed.Count(data.WithinTarget), closed.Count));
        }).OrderByDescending(p => p.Boxes).ThenBy(p => p.FullName, StringComparer.OrdinalIgnoreCase).ToList();

        // ---- whoever pressed Completed (picker or supervisor), and whoever rejected
        var closedBy = completed.Where(o => o.CompletedBy != null).ToLookup(o => o.CompletedBy!, StringComparer.OrdinalIgnoreCase);
        var rejectedBy = orders.Where(o => o.State == OrderState.Rejected && o.RejectedBy != null)
            .ToLookup(o => o.RejectedBy!, StringComparer.OrdinalIgnoreCase);
        var completers = closedBy.Select(g => g.Key).Union(rejectedBy.Select(g => g.Key), StringComparer.OrdinalIgnoreCase)
            .Where(Shown)
            .Select(name =>
            {
                var mine = closedBy[name].ToList();
                var mineTimed = mine.Where(o => o.CompletedAt != null).ToList();
                var waits = mineTimed.Where(o => o.Work.Count > 0).Select(o => data.Stages(o).Closing).ToList();
                return new CompleterProductivityDto(
                    name, data.FullName(name), data.Role(name), mine.Count, mine.Sum(o => o.Boxes),
                    data.Average(mineTimed.Select(data.Tat)), data.Median(mineTimed.Select(data.Tat)),
                    ProductivityContext.Percent(mineTimed.Count(data.WithinTarget), mineTimed.Count), data.Average(waits),
                    rejectedBy[name].Count());
            })
            .OrderByDescending(c => c.Orders).ThenBy(c => c.FullName, StringComparer.OrdinalIgnoreCase).ToList();

        var uploaders = orders.Where(o => o.UploadedBy != null && Shown(o.UploadedBy))
            .GroupBy(o => o.UploadedBy!, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var rejected = g.Count(o => o.State == OrderState.Rejected);
                return new UploaderProductivityDto(g.Key, data.FullName(g.Key), g.Count(), rejected,
                    ProductivityContext.Percent(rejected, g.Count()) ?? 0);
            })
            .OrderByDescending(u => u.Uploaded).ThenBy(u => u.FullName, StringComparer.OrdinalIgnoreCase).ToList();

        var userOptions = data.Orders
            .SelectMany(o => o.Work.Select(w => w.UserName).Concat(new[] { o.UploadedBy, o.CompletedBy, o.RejectedBy }.OfType<string>()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new ProductivityUserDto(name, data.FullName(name)))
            .OrderBy(u => u.FullName, StringComparer.OrdinalIgnoreCase).ToList();
        var warehouses = await db.Warehouses.AsNoTracking().OrderBy(w => w.Code)
            .Select(w => new ProductivityWarehouseDto(w.Id, w.Code)).ToListAsync(cancellationToken);

        return new ProductivityAnalysisDto(
            request.Direction, data.From, data.To, ProductivityContext.ToDto(data.Settings), data.TargetMinutes, kpis, stages, days, hours,
            aging, pickers, completers, uploaders, userOptions, warehouses);
    }
}

public sealed class GetProductivityOrdersHandler(IApplicationDbContext db, IUserManagementService users, IDateTimeProvider clock)
    : IRequestHandler<GetProductivityOrdersQuery, ProductivityOrdersDto>
{
    public async Task<ProductivityOrdersDto> Handle(GetProductivityOrdersQuery request, CancellationToken cancellationToken)
    {
        var data = await ProductivityContext.LoadAsync(
            db, users, clock, request.Direction, request.From, request.To, request.WarehouseId, cancellationToken);
        var user = string.IsNullOrWhiteSpace(request.UserName) ? null : request.UserName.Trim();
        var button = request.Direction == ProductivityDirection.Inward ? "Unloading Completed" : "Loading Completed";

        var rows = data.Orders
            .Where(o => user is null || o.Involves(user))
            .Select(o => ToDto(data, o, button))
            .Where(r => request.Filter switch
            {
                ProductivityOrderFilter.Late => r.WithinTarget == false,
                ProductivityOrderFilter.Open => r.Order.State == OrderState.Open,
                ProductivityOrderFilter.Completed => r.Order.State == OrderState.Completed,
                _ => true
            });
        var ordered = (request.Filter == ProductivityOrderFilter.Late
                ? rows.OrderByDescending(r => r.Dto.Tat?.WorkingMinutes).ThenByDescending(r => r.Dto.Tat?.ElapsedMinutes)
                : rows.OrderByDescending(r => r.Order.UploadedAt))
            .ThenByDescending(r => r.Order.Id)
            .Select(r => r.Dto)
            .ToList();

        var size = Math.Max(1, request.PageSize);
        var page = Math.Clamp(request.PageNumber, 1, Math.Max(1, (int)Math.Ceiling(ordered.Count / (double)size)));
        return new ProductivityOrdersDto(ordered.Skip((page - 1) * size).Take(size).ToList(), ordered.Count, page, size);
    }

    private static (OrderTiming Order, ProductivityOrderDto Dto, bool? WithinTarget) ToDto(ProductivityContext data, OrderTiming o, string button)
    {
        DurationDto? tat = null;
        bool? withinTarget = null;
        if (o.State == OrderState.Completed && o.CompletedAt != null)
        {
            tat = data.Tat(o);
            withinTarget = data.WithinTarget(o);
        }
        else if (o.State == OrderState.Open)
        {
            tat = data.Between(o.UploadedAt, data.Now);
            if (tat.WorkingMinutes > data.TargetMinutes) withinTarget = false; // already over target, not finished yet
        }

        var stages = o.State == OrderState.Completed && o.CompletedAt != null && o.Work.Count > 0 ? data.Stages(o) : default;
        var status = o.State switch
        {
            OrderState.Completed => o.CompletedAt is null ? "Completed (time not recorded)" : "Completed",
            OrderState.Rejected => "Rejected",
            OrderState.NotRequired => "Nothing to complete",
            _ when o.SubmittedItems == 0 => "Waiting to start",
            _ when o.SubmittedItems < o.Items => "In progress",
            _ => $"Awaiting {button}"
        };
        var dto = new ProductivityOrderDto(
            o.Id, o.Reference, o.UploadedAt, o.UploadedBy is null ? "-" : data.FullName(o.UploadedBy), o.VehicleNumber, status, o.Boxes,
            o.Items, o.SubmittedItems,
            o.Work.Select(w => w.UserName).Distinct(StringComparer.OrdinalIgnoreCase).Select(data.FullName).ToList(),
            o.CompletedBy is null ? null : data.FullName(o.CompletedBy), o.CompletedAt, tat,
            stages.Waiting, stages.Execution, stages.Closing, withinTarget,
            data.LocalText(o.UploadedAt), o.CompletedAt is { } done ? data.LocalText(done) : null);
        return (o, dto, withinTarget);
    }
}
