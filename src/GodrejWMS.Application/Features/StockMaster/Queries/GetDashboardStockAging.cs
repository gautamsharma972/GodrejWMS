using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.StockMaster.Queries;

/// <summary>Boxes of one material in one age group, with the codes the dashboard filters on.</summary>
public sealed record StockAgingRowDto(
    long MaterialNumber, string MaterialDescription, string BrandCode, string AopCode, string AgeBucket, decimal Boxes);

/// <summary>Stock on hand by material and age group for the dashboard (same age groups as the Aging report). The dashboard filters
/// and adds up these rows itself, so changing a filter needs no further query.</summary>
public sealed record GetDashboardStockAgingQuery : IRequest<IReadOnlyList<StockAgingRowDto>>;

public sealed class GetDashboardStockAgingHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<GetDashboardStockAgingQuery, IReadOnlyList<StockAgingRowDto>>
{
    public const string NoBrand = "No Brand";
    public const string NoAop = "No AOP";

    public async Task<IReadOnlyList<StockAgingRowDto>> Handle(GetDashboardStockAgingQuery request, CancellationToken cancellationToken)
    {
        var stock = await db.StockBatches.AsNoTracking()
            .Where(b => b.QuantityBoxes > 0)
            .GroupBy(b => new
            {
                b.MfgMonth,
                b.Material.MaterialNumber,
                b.Material.Description,
                Brand = b.Material.Brand != null ? b.Material.Brand.Code : null,
                Aop = b.Material.AopDescription != null ? b.Material.AopDescription.Code : null
            })
            .Select(g => new
            {
                g.Key.MfgMonth, g.Key.MaterialNumber, g.Key.Description, g.Key.Brand, g.Key.Aop, Boxes = g.Sum(b => b.QuantityBoxes)
            })
            .ToListAsync(cancellationToken);

        var today = clock.Today;
        return stock
            .GroupBy(s => new
            {
                s.MaterialNumber,
                s.Description,
                Brand = string.IsNullOrWhiteSpace(s.Brand) ? NoBrand : s.Brand,
                Aop = string.IsNullOrWhiteSpace(s.Aop) ? NoAop : s.Aop,
                Bucket = InventoryAgeBuckets.For(today.DayNumber - MfgMonthParser.ToDateOnly(s.MfgMonth).DayNumber)
            })
            .Select(g => new StockAgingRowDto(
                g.Key.MaterialNumber, g.Key.Description, g.Key.Brand, g.Key.Aop, g.Key.Bucket, g.Sum(s => s.Boxes)))
            .OrderBy(r => r.MaterialNumber).ThenBy(r => InventoryAgeBuckets.SortOrder(r.AgeBucket))
            .ToList();
    }
}
