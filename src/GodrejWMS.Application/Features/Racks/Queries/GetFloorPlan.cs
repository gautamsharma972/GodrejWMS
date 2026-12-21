using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Racks.Queries;

/// <summary>One thing drawn on the floor plan. <see cref="Kind"/> is "Area" (a floor area: one cell per location) or the name of a
/// <see cref="FloorLayoutBlockKind"/> (a non-storage block). <see cref="Cells"/> is the width in cells; 0 means "to the end of the row".</summary>
public sealed record FloorPlanItemDto(
    string Kind, string Label, int? RackId, int FirstColumn, int Columns, int Row, int StartColumn, int Cells, int RowSpan, int GangwayAfter = 0)
{
    public bool IsArea => Kind == "Area";
}

/// <summary>The warehouse's one cross gangway runs between location 27 and 28 of the racks and of floor area F-01, so the columns line up.</summary>
public static class FloorPlanGangway
{
    public const int AfterColumn = 27;
    public const int Cells = 2;
    public static bool Applies(string areaCode) => areaCode is "F01" or "F-01";
}

/// <summary>The floor drawn north to south as a grid: <see cref="Rows"/> run from the top of the building down, items sit left to right.</summary>
public sealed record FloorPlanDto(int WarehouseId, int TotalRows, int TotalCells, IReadOnlyList<FloorPlanItemDto> Items, IReadOnlySet<int> PlacedRackIds)
{
    public bool HasPlan => Items.Count > 0;
}

/// <summary>
/// The floor plan of a warehouse: floor areas that have a Map row (Rack.MapRow / MapOrder) plus its non-storage layout blocks
/// (gangways, free pallet area, cage and export area, office) on the same row grid. Rows are numbered in the order of their Map row;
/// within a row the items run by Map order. A block with a row span also occupies the cells below it in the next rows, so later rows
/// start to its right or left of it. Floor areas without a Map row are not part of the plan.
/// </summary>
public sealed record GetFloorPlanQuery(int WarehouseId) : IRequest<FloorPlanDto>;

public sealed class GetFloorPlanHandler(IApplicationDbContext db, IWarehouseAccessService access) : IRequestHandler<GetFloorPlanQuery, FloorPlanDto>
{
    public async Task<FloorPlanDto> Handle(GetFloorPlanQuery request, CancellationToken cancellationToken)
    {
        if (!await access.HasAccessAsync(request.WarehouseId, cancellationToken))
        {
            throw new UnauthorizedAccessException("This warehouse is not assigned to you.");
        }

        var areas = await db.Racks.AsNoTracking()
            .Where(r => r.WarehouseId == request.WarehouseId && r.IsActive && !r.IsSystem && r.MapRow != null
                        && r.PalletPositions.Any(p => !p.IsVirtual && p.LocationType.AllowMixedMaterials))
            .Select(r => new { r.Id, r.Code, r.MapRow, r.MapOrder, r.FromColumn, r.Columns })
            .ToListAsync(cancellationToken);
        var blocks = await db.FloorLayoutBlocks.AsNoTracking()
            .Where(b => b.WarehouseId == request.WarehouseId && b.IsActive)
            .ToListAsync(cancellationToken);

        var entries = areas
            .Select(a => (Row: a.MapRow!.Value, Order: a.MapOrder ?? int.MaxValue, Tie: a.Code,
                Make: new Func<int, int, FloorPlanItemDto>((row, start) =>
                    new FloorPlanItemDto("Area", a.Code, a.Id, a.FromColumn, a.Columns, row, start,
                        a.Columns + (FloorPlanGangway.Applies(a.Code) ? FloorPlanGangway.Cells : 0), 1,
                        FloorPlanGangway.Applies(a.Code) ? FloorPlanGangway.AfterColumn : 0))))
            .Concat(blocks.Select(b => (Row: b.MapRow, Order: b.MapOrder ?? int.MaxValue, Tie: b.Label,
                Make: new Func<int, int, FloorPlanItemDto>((row, start) =>
                    new FloorPlanItemDto(b.Kind.ToString(), b.Label, null, 0, 0, row, start, Math.Max(0, b.Cells), Math.Max(1, b.RowSpan))))))
            .ToList();

        var rowNumbers = entries.Select(e => e.Row).Distinct().Order().Select((mapRow, index) => (mapRow, index: index + 1)).ToDictionary(x => x.mapRow, x => x.index);
        var occupied = new Dictionary<int, HashSet<int>>();
        var items = new List<FloorPlanItemDto>();
        foreach (var group in entries.GroupBy(e => e.Row).OrderBy(g => g.Key))
        {
            var row = rowNumbers[group.Key];
            var taken = occupied.GetValueOrDefault(row) ?? [];
            var cursor = 1;
            foreach (var entry in group.OrderBy(e => e.Order).ThenBy(e => e.Tie, StringComparer.Ordinal))
            {
                while (taken.Contains(cursor)) cursor++;
                var item = entry.Make(row, cursor);
                items.Add(item);
                for (var below = 1; below < item.RowSpan; below++)
                {
                    var set = occupied.TryGetValue(row + below, out var existing) ? existing : occupied[row + below] = [];
                    for (var c = item.StartColumn; c < item.StartColumn + Math.Max(1, item.Cells); c++) set.Add(c);
                }

                cursor += Math.Max(1, item.Cells);
            }
        }

        var totalCells = items.Count == 0 ? 0 : items.Max(i => i.StartColumn + Math.Max(1, i.Cells) - 1);
        return new FloorPlanDto(request.WarehouseId, rowNumbers.Count, totalCells, items, areas.Select(a => a.Id).ToHashSet());
    }
}
