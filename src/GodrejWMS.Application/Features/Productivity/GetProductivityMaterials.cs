using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Productivity;

/// <summary>Destination-wise pullout and AOP Code-wise inward / outward boxes of the orders uploaded in the period. Rejected
/// orders are left out.</summary>
[RequiresPermission(PermissionKeys.Reports.Productivity)]
public sealed record GetProductivityMaterialsQuery(DateOnly? From = null, DateOnly? To = null, int? WarehouseId = null)
    : IRequest<ProductivityMaterialsDto>;

public sealed class GetProductivityMaterialsHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<GetProductivityMaterialsQuery, ProductivityMaterialsDto>
{
    public const string NoDestination = "Not specified";
    public const string NoAop = "No AOP";

    private sealed record Row(string Group, int OrderId, long MaterialNumber, string Description, decimal Boxes, bool Pending);

    public async Task<ProductivityMaterialsDto> Handle(GetProductivityMaterialsQuery request, CancellationToken cancellationToken)
    {
        var calendar = WorkingCalendar.From(await ProductivityData.SettingsAsync(db, cancellationToken));
        var period = calendar.Period(clock.UtcNow, request.From, request.To);

        var outwardQuery = db.PulloutTransactionLines.AsNoTracking()
            .Where(l => !l.PulloutTransaction.IsRejected
                && l.PulloutTransaction.CreatedAt >= period.StartUtc && l.PulloutTransaction.CreatedAt < period.EndUtc);
        var inwardQuery = db.InwardTransactionLines.AsNoTracking()
            .Where(l => !l.InwardTransaction.IsRejected
                && l.InwardTransaction.CreatedAt >= period.StartUtc && l.InwardTransaction.CreatedAt < period.EndUtc);
        var unsavedQuery = db.InwardUnsavedLines.AsNoTracking()
            .Where(l => !l.InwardTransaction.IsRejected
                && l.InwardTransaction.CreatedAt >= period.StartUtc && l.InwardTransaction.CreatedAt < period.EndUtc);
        if (request.WarehouseId is { } wh)
        {
            outwardQuery = outwardQuery.Where(l => l.PulloutTransaction.WarehouseId == wh);
            inwardQuery = inwardQuery.Where(l => l.InwardTransaction.WarehouseId == wh);
            unsavedQuery = unsavedQuery.Where(l => l.InwardTransaction.WarehouseId == wh);
        }

        var outward = await outwardQuery.Select(l => new
        {
            l.Id, l.PulloutTransactionId, l.PlantName, l.Material.MaterialNumber, l.Material.Description,
            Aop = l.Material.AopDescription != null ? l.Material.AopDescription.Code : null,
            Boxes = l.PickedQuantityBoxes,
            Pending = l.PulloutTransaction.ConfirmedAt == null && (!l.PulloutTransaction.IsConfirmed || l.PulloutTransaction.UploadHash != null)
        }).ToListAsync(cancellationToken);
        var inward = await inwardQuery.Select(l => new
        {
            l.InwardTransactionId, l.Material.MaterialNumber, l.Material.Description,
            Aop = l.Material.AopDescription != null ? l.Material.AopDescription.Code : null,
            Boxes = l.RequestedQuantityBoxes,
            // Still pending while any put-away row has not been locked by "Unloading Completed".
            Pending = l.InwardTransaction.Lines.Any(x => x.Putaways.Any(p => !p.IsExcludedLocked))
        }).ToListAsync(cancellationToken);
        var unsaved = await unsavedQuery.SumAsync(l => (decimal?)l.QuantityBoxes, cancellationToken) ?? 0m;

        // A line without a destination takes the first one entered on its pullout, as the pick-list screens show it.
        var firstDestination = outward.Where(l => !string.IsNullOrWhiteSpace(l.PlantName))
            .GroupBy(l => l.PulloutTransactionId)
            .ToDictionary(g => g.Key, g => g.OrderBy(l => l.Id).First().PlantName!);

        var destinations = outward.Select(l => new Row(
            (!string.IsNullOrWhiteSpace(l.PlantName) ? l.PlantName! : firstDestination.GetValueOrDefault(l.PulloutTransactionId) ?? NoDestination).Trim(),
            l.PulloutTransactionId, l.MaterialNumber, l.Description, l.Boxes, l.Pending));
        var aopOut = outward.Select(l => new Row(
            string.IsNullOrWhiteSpace(l.Aop) ? NoAop : l.Aop, l.PulloutTransactionId, l.MaterialNumber, l.Description, l.Boxes, l.Pending));
        var aopIn = inward.Select(l => new Row(
            string.IsNullOrWhiteSpace(l.Aop) ? NoAop : l.Aop, l.InwardTransactionId, l.MaterialNumber, l.Description, l.Boxes, l.Pending));

        return new ProductivityMaterialsDto(period.From, period.To, Breakdown(destinations), Breakdown(aopIn), Breakdown(aopOut), unsaved);
    }

    private static ProductivityBreakdownDto Breakdown(IEnumerable<Row> rows)
    {
        var list = rows.ToList();
        var total = list.Sum(r => r.Boxes);
        var slices = list.GroupBy(r => r.Group, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var boxes = g.Sum(r => r.Boxes);
                var materials = g.GroupBy(r => r.MaterialNumber)
                    .Select(m => new ProductivityMaterialDto(m.Key, m.First().Description, m.Sum(r => r.Boxes)))
                    .OrderByDescending(m => m.Boxes).ThenBy(m => m.MaterialNumber)
                    .ToList();
                return new ProductivitySliceDto(
                    g.First().Group, boxes, total <= 0 ? 0 : Math.Round(boxes * 100 / total, 1), g.Select(r => r.OrderId).Distinct().Count(),
                    materials.Count, g.Where(r => r.Pending).Sum(r => r.Boxes), materials);
            })
            .OrderByDescending(s => s.Boxes).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ProductivityBreakdownDto(total, slices);
    }
}
