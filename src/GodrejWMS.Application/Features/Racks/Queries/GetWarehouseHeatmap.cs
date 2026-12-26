using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Racks.Queries;

/// <summary>What the colour of a heatmap square means.</summary>
public enum HeatmapBasis
{
    /// <summary>How full the location is: pallets on the floor, boxes against capacity in racks (same figures as put-away).</summary>
    Fill,
    /// <summary>Picks submitted from the location in the last N days.</summary>
    PickActivity,
    /// <summary>Put-aways into the location in the last N days.</summary>
    PutawayActivity,
    /// <summary>Months since the oldest PKM in the location.</summary>
    StockAge,
    /// <summary>Empty, in stock, GIT-IN, GIT-OUT, over capacity or inactive.</summary>
    Status
}

/// <summary>One location. <see cref="Band"/>: -1 inactive, 0 empty / nothing, 1 (low, green) to 5 (high, red).</summary>
public sealed record HeatmapCellDto(
    int PalletPositionId, int RackId, int Column, int Level, string LocationCode, string LocationTypeName, int ZoneTypeId, string ZoneName,
    bool IsFloor, bool IsActive, decimal Value, int Band, string ValueText, string Materials, int MaxPallets, int PalletsUsed, decimal Boxes,
    decimal FillPercent, string SearchText = "");

/// <summary>One rack column with every level averaged, for the "All levels" view; <see cref="LevelsText"/> lists each level for the tooltip.</summary>
public sealed record HeatmapColumnDto(int RackId, int Column, decimal Value, int Band, string ValueText, string LevelsText, int FirstPositionId);

public sealed record HeatmapRackDto(int RackId, string Code, string Name, bool IsFloor, int Columns, int Levels, int? MapRow, int? MapOrder, string ZoneName);

public sealed record HeatmapLegendDto(int Band, string Label);

public sealed record WarehouseHeatmapDto(
    HeatmapBasis BasedOn, string MetricName, int? Level, int Days, int MaxLevel,
    IReadOnlyList<HeatmapRackDto> Racks, IReadOnlyList<HeatmapCellDto> Cells, IReadOnlyList<HeatmapColumnDto> Columns,
    IReadOnlyList<HeatmapLegendDto> Legend, int TotalLocations, decimal PercentFull, int EmptyLocations, int FreeFloorPallets,
    IReadOnlyList<HeatmapCellDto> Busiest);

/// <summary>
/// Every rack and floor location of a warehouse on one screen (virtual and GIT locations left out), coloured by the chosen measure.
/// Fill and pallets come from <see cref="LocationFill"/>, so the heatmap agrees with put-away, the rack maps and the Floor Map; activity
/// comes from existing pick and put-away records. <paramref name="Level"/> limits racks to one level (floor locations are ground level).
/// </summary>
public sealed record GetWarehouseHeatmapQuery(int WarehouseId, HeatmapBasis BasedOn = HeatmapBasis.Fill, int? Level = null, int Days = 30)
    : IRequest<WarehouseHeatmapDto>;

public sealed class GetWarehouseHeatmapHandler(IApplicationDbContext db, IWarehouseAccessService access, IDateTimeProvider clock)
    : IRequestHandler<GetWarehouseHeatmapQuery, WarehouseHeatmapDto>
{
    public async Task<WarehouseHeatmapDto> Handle(GetWarehouseHeatmapQuery request, CancellationToken cancellationToken)
    {
        if (!await access.HasAccessAsync(request.WarehouseId, cancellationToken))
        {
            throw new UnauthorizedAccessException("This warehouse is not assigned to you.");
        }

        var days = Math.Clamp(request.Days, 1, 365);
        var fill = await LocationFill.LoadAsync(db, request.WarehouseId, cancellationToken);
        var positions = (await db.PalletPositions.AsNoTracking()
                .Include(p => p.Rack)
                .Include(p => p.LocationType)
                .Include(p => p.ZoneType)
                .Where(p => p.Rack.WarehouseId == request.WarehouseId && !p.IsVirtual && p.Rack.IsActive)
                .ToListAsync(cancellationToken))
            .Where(p => !StorageRules.IsSystemLocation(p))
            .ToList();
        var maxLevel = positions.Count == 0 ? 1 : positions.Max(p => p.Level);

        var since = clock.UtcNow.AddDays(-days);
        var activity = request.BasedOn switch
        {
            HeatmapBasis.PickActivity => (await db.PulloutPicks.AsNoTracking()
                    .Where(p => p.PickedAt != null && p.PickedAt >= since && p.PalletPosition.Rack.WarehouseId == request.WarehouseId)
                    .Select(p => p.PalletPositionId).ToListAsync(cancellationToken))
                .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count()),
            HeatmapBasis.PutawayActivity => (await db.InwardPutaways.AsNoTracking()
                    .Where(p => p.IsConfirmed && p.ConfirmedAt != null && p.ConfirmedAt >= since && p.PalletPosition.Rack.WarehouseId == request.WarehouseId)
                    .Select(p => p.PalletPositionId).ToListAsync(cancellationToken))
                .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count()),
            _ => []
        };
        var maxActivity = activity.Count == 0 ? 0 : activity.Values.Max();
        var today = clock.Today;

        var cells = new List<HeatmapCellDto>();
        foreach (var p in positions)
        {
            var f = fill.FillOf(p);
            var items = fill.ItemsAt(p.Id);
            var isFloor = fill.Rules.IsMixed(p);
            var materials = string.Join(", ", items.GroupBy(i => i.MaterialNumber).OrderBy(g => g.Key).Select(g => $"{g.Key} ({g.Sum(i => i.Boxes):0.###})"));
            var (value, band, text) = Measure(request.BasedOn, p.IsActive, f, items, activity.GetValueOrDefault(p.Id), maxActivity, today,
                fill.GitInReferences.ContainsKey(p.Id), fill.GitOutReferences.ContainsKey(p.Id), days);
            cells.Add(new HeatmapCellDto(p.Id, p.RackId, p.Column, p.Level, p.LocationCode, p.LocationType?.DisplayName ?? "-", p.ZoneTypeId,
                p.ZoneType?.DisplayName ?? "-", isFloor, p.IsActive, value, band, text, materials, p.MaxPallets, f.PalletsUsed, f.Boxes, f.FillPercent,
                string.Join(" ", items.Select(i => i.MaterialNumber + " " + i.MaterialDescription).Distinct())));
        }

        var shown = request.Level is { } level ? cells.Where(c => c.IsFloor ? level == 1 : c.Level == level).ToList() : cells;
        var columns = request.Level is null
            ? shown.Where(c => !c.IsFloor).GroupBy(c => (c.RackId, c.Column))
                .Select(g => Column(request.BasedOn, g.OrderBy(c => c.Level).ToList(), maxActivity))
                .ToList()
            : [];

        var floorRackIds = cells.Where(c => c.IsFloor).Select(c => c.RackId).ToHashSet();
        // Grouped by id: the locations are loaded without tracking, so each one carries its own copy of its rack.
        var racks = positions.GroupBy(p => p.RackId)
            .Select(g => (Rack: g.First().Rack, Positions: g.ToList()))
            .Select(x => new HeatmapRackDto(x.Rack.Id, x.Rack.Code, string.IsNullOrWhiteSpace(x.Rack.Name) ? x.Rack.Code : x.Rack.Name,
                floorRackIds.Contains(x.Rack.Id), x.Positions.Max(p => p.Column), x.Positions.Max(p => p.Level), x.Rack.MapRow, x.Rack.MapOrder,
                x.Positions.GroupBy(p => p.ZoneType?.DisplayName ?? "-").OrderByDescending(z => z.Count()).First().Key))
            .OrderBy(r => r.MapRow ?? int.MaxValue).ThenBy(r => r.MapOrder ?? int.MaxValue).ThenBy(r => r.Code, StringComparer.Ordinal)
            .ToList();

        var active = cells.Where(c => c.IsActive).ToList();
        var palletsTotal = active.Sum(c => c.MaxPallets);
        var palletsUsed = active.Sum(c => Math.Min(c.PalletsUsed, c.MaxPallets));
        var busiest = shown.Where(c => c.IsActive && c.Value > 0).OrderByDescending(c => c.Value).ThenBy(c => c.LocationCode).Take(5).ToList();
        return new WarehouseHeatmapDto(request.BasedOn, MetricName(request.BasedOn, days), request.Level, days, maxLevel, racks, shown, columns,
            Legend(request.BasedOn, maxActivity), active.Count, palletsTotal > 0 ? Math.Round(100m * palletsUsed / palletsTotal, 1) : 0m,
            active.Count(c => c.Boxes <= 0 && c.PalletsUsed == 0), active.Where(c => c.IsFloor).Sum(c => Math.Max(0, c.MaxPallets - c.PalletsUsed)),
            busiest);
    }

    internal static (decimal Value, int Band, string Text) Measure(
        HeatmapBasis basis, bool isActive, PositionFill fill, IReadOnlyList<LocationItem> items, int activity, int maxActivity, DateOnly today,
        bool gitIn, bool gitOut, int days)
    {
        if (!isActive)
        {
            return (0, -1, "Inactive");
        }

        switch (basis)
        {
            case HeatmapBasis.PickActivity:
            case HeatmapBasis.PutawayActivity:
                return (activity, ActivityBand(activity, maxActivity),
                    $"{activity} {(basis == HeatmapBasis.PickActivity ? "pick(s)" : "put-away(s)")} in {days} days");
            case HeatmapBasis.StockAge:
            {
                var oldest = items.Where(i => i.Kind == LocationItemKind.Stock && i.MfgMonth is not null).Select(i => i.MfgMonth!.Value).DefaultIfEmpty().Min();
                if (oldest == 0)
                {
                    return (0, 0, "No stock");
                }

                var months = Math.Max(0, (today.Year - oldest / 100) * 12 + today.Month - oldest % 100);
                return (months, AgeBand(months), $"Oldest PKM {MfgMonthParser.Format(oldest)} ({months} month(s))");
            }
            case HeatmapBasis.Status:
            {
                var (band, text) = fill.IsOver ? (5, "Over capacity")
                    : gitOut ? (4, "GIT-OUT (waiting to be picked)")
                    : gitIn ? (3, "GIT-IN (put-away not submitted)")
                    : items.Any(i => i.Kind == LocationItemKind.Reserved) ? (2, "Reserved")
                    : fill.IsEmpty ? (0, "Empty")
                    : (1, "In stock");
                return (band, band, text);
            }
            default:
                return (Math.Round(fill.FillPercent, 1), fill.IsEmpty ? 0 : FillBand(fill.FillPercent),
                    fill.IsMixed ? $"{fill.PalletsUsed}/{fill.MaxPallets} pallets ({fill.FillPercent:0}%)" : $"{fill.Boxes:0.###}/{fill.CapacityBoxes?.ToString("0.###") ?? "-"} boxes ({fill.FillPercent:0}%)");
        }
    }

    private static HeatmapColumnDto Column(HeatmapBasis basis, IReadOnlyList<HeatmapCellDto> levels, int maxActivity)
    {
        var active = levels.Where(c => c.IsActive).ToList();
        var levelsText = string.Join("\n", levels.Select(c => $"{c.LocationCode}: {c.ValueText}"));
        if (active.Count == 0)
        {
            return new HeatmapColumnDto(levels[0].RackId, levels[0].Column, 0, -1, "Inactive", levelsText, levels[0].PalletPositionId);
        }

        if (basis == HeatmapBasis.Status)
        {
            var worst = active.MaxBy(c => c.Band)!;
            return new HeatmapColumnDto(worst.RackId, worst.Column, worst.Value, worst.Band, worst.ValueText, levelsText, levels[0].PalletPositionId);
        }

        var average = Math.Round(active.Average(c => c.Value), 1);
        var band = active.All(c => c.Band == 0) ? 0 : basis switch
        {
            HeatmapBasis.PickActivity or HeatmapBasis.PutawayActivity => ActivityBand(average, maxActivity),
            HeatmapBasis.StockAge => AgeBand(average),
            _ => FillBand(average)
        };
        var text = basis switch
        {
            HeatmapBasis.Fill => $"Average {average:0}% full",
            HeatmapBasis.StockAge => $"Average {average:0.#} month(s) old",
            _ => $"Average {average:0.#} per level"
        };
        return new HeatmapColumnDto(levels[0].RackId, levels[0].Column, average, Math.Max(band, average > 0 ? 1 : 0), text, levelsText, levels[0].PalletPositionId);
    }

    private static int FillBand(decimal percent) => percent switch { <= 20 => 1, <= 40 => 2, <= 60 => 3, <= 80 => 4, _ => 5 };

    private static int AgeBand(decimal months) => months switch { < 3 => 1, < 6 => 2, < 9 => 3, < 12 => 4, _ => 5 };

    private static int ActivityBand(decimal count, int max)
    {
        if (count <= 0 || max <= 0)
        {
            return 0;
        }

        return Math.Clamp((int)Math.Ceiling(5m * count / max), 1, 5);
    }

    private static string MetricName(HeatmapBasis basis, int days) => basis switch
    {
        HeatmapBasis.PickActivity => $"Picks in the last {days} days",
        HeatmapBasis.PutawayActivity => $"Put-aways in the last {days} days",
        HeatmapBasis.StockAge => "Stock age (oldest PKM)",
        HeatmapBasis.Status => "Empty / reserved / blocked",
        _ => "Fill % of capacity"
    };

    internal static IReadOnlyList<HeatmapLegendDto> Legend(HeatmapBasis basis, int maxActivity) => basis switch
    {
        HeatmapBasis.PickActivity or HeatmapBasis.PutawayActivity =>
        [
            new(0, "None"),
            .. Enumerable.Range(1, 5).Select(b => new HeatmapLegendDto(b, maxActivity == 0 ? "-" : ActivityRange(b, maxActivity))),
            new(-1, "Inactive")
        ],
        HeatmapBasis.StockAge => [new(0, "No stock"), new(1, "Under 3 months"), new(2, "3-6 months"), new(3, "6-9 months"), new(4, "9-12 months"), new(5, "12 months or more"), new(-1, "Inactive")],
        HeatmapBasis.Status => [new(0, "Empty"), new(1, "In stock"), new(2, "Reserved"), new(3, "GIT-IN"), new(4, "GIT-OUT"), new(5, "Over capacity"), new(-1, "Inactive")],
        _ => [new(0, "Empty"), new(1, "1-20%"), new(2, "21-40%"), new(3, "41-60%"), new(4, "61-80%"), new(5, "Over 80%"), new(-1, "Inactive")]
    };

    private static string ActivityRange(int band, int max)
    {
        var low = (int)Math.Floor(max * (band - 1) / 5m) + 1;
        var high = (int)Math.Floor(max * band / 5m);
        return low >= high ? $"{high}" : $"{low}-{high}";
    }
}
