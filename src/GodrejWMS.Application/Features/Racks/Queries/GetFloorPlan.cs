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

    /// <summary>Annex storage blocks (aerosol cages): rack codes of the cage rows inside, north to south (west to east when <see cref="Vertical"/>).</summary>
    public IReadOnlyList<string>? HoldsCodes { get; init; }

    /// <summary>The cage rows inside, as areas (one cell per location), in <see cref="HoldsCodes"/> order.</summary>
    public IReadOnlyList<FloorPlanItemDto>? Inner { get; init; }

    /// <summary>The rows inside run north-south (side by side) instead of east-west (one above the other).</summary>
    public bool Vertical { get; init; }
}

/// <summary>The floor drawn north to south as a grid: <see cref="TotalRows"/> run from the top of the building down, items sit left to right.
/// Everything comes from the warehouse's own layout data, so each warehouse has its own plan:
/// <see cref="GangwayAfterColumn"/> / <see cref="GangwayCells"/>: the cross gangway through the rack rows (Warehouse.MapGangwayAfterColumn,
/// <see cref="NoGangway"/> when it has none) and on through the floor areas that have Rack.MapGangwayAfter.
/// <see cref="Annex"/>: the warehouse's south section (layout blocks of section Annex), lined up under the floor area
/// <see cref="AnnexBelowArea"/>; <see cref="AnnexColumnsBeforeGangway"/> = that area's locations before the gangway, <see cref="AnnexRows"/> its rows.</summary>
public sealed record FloorPlanDto(int WarehouseId, int TotalRows, int TotalCells, IReadOnlyList<FloorPlanItemDto> Items, IReadOnlySet<int> PlacedRackIds,
    IReadOnlyList<FloorPlanItemDto>? Annex = null)
{
    /// <summary>Stands for "no cross gangway": larger than any rack row, so no column is ever after it.</summary>
    public const int NoGangway = 100_000;

    public bool HasPlan => Items.Count > 0;

    public int GangwayAfterColumn { get; init; } = NoGangway;

    public int GangwayCells { get; init; }

    public bool HasGangway => GangwayAfterColumn < NoGangway && GangwayCells > 0;

    public string? AnnexBelowArea { get; init; }

    /// <summary>Labels on the west staging strip beside rack rows: <see cref="FloorPlanItemDto.Label"/> and the rack codes
    /// (<see cref="FloorPlanItemDto.HoldsCodes"/>) of the rows they stand beside.</summary>
    public IReadOnlyList<FloorPlanItemDto> StripLabels { get; init; } = [];

    public int AnnexColumnsBeforeGangway { get; init; }

    public int AnnexRows { get; init; }

    /// <summary>The floor area the south section lines up under (null when there is none).</summary>
    public FloorPlanItemDto? AnnexAnchor => AnnexBelowArea is null ? null
        : Items.FirstOrDefault(i => i.IsArea && SameArea(i.Label, AnnexBelowArea));

    /// <summary>Grid column of a column of the anchor area on the south section's grid: 1 and 2 = the staging strip's outer and inner half
    /// (columns -1, 0), 3 = an empty spacer, then the area's locations before the gangway, the gangway, the locations after it.</summary>
    public int AnnexGridColumn(int column) =>
        column <= 0 ? column + 2 : column <= AnnexColumnsBeforeGangway || AnnexColumnsBeforeGangway == 0 ? column + 3 : column + 4;

    /// <summary>Area codes compared without case and hyphens (F01 = F-01).</summary>
    public static bool SameArea(string? a, string? b) =>
        string.Equals(a?.Replace("-", string.Empty), b?.Replace("-", string.Empty), StringComparison.OrdinalIgnoreCase);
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

        var layout = await db.Warehouses.AsNoTracking().Where(w => w.Id == request.WarehouseId)
            .Select(w => new { w.MapGangwayAfterColumn, w.MapGangwayCells, w.MapAnnexBelowArea })
            .FirstOrDefaultAsync(cancellationToken);
        var hasGangway = layout?.MapGangwayAfterColumn is > 0 && layout.MapGangwayCells > 0;
        var gangwayCells = hasGangway ? layout!.MapGangwayCells : 0;

        var areas = await db.Racks.AsNoTracking()
            .Where(r => r.WarehouseId == request.WarehouseId && r.IsActive && !r.IsSystem && r.MapRow != null
                        && r.PalletPositions.Any(p => !p.IsVirtual && p.LocationType.AllowMixedMaterials))
            .Select(r => new { r.Id, r.Code, r.MapRow, r.MapOrder, r.FromColumn, r.Columns, r.MapGangwayAfter })
            .ToListAsync(cancellationToken);
        var allBlocks = await db.FloorLayoutBlocks.AsNoTracking()
            .Where(b => b.WarehouseId == request.WarehouseId && b.IsActive)
            .ToListAsync(cancellationToken);
        var stripLabels = allBlocks.Where(b => b.Kind == FloorLayoutBlockKind.StripLabel && !string.IsNullOrWhiteSpace(b.HoldsRackCodes))
            .OrderBy(b => b.MapOrder ?? int.MaxValue)
            .Select(b => new FloorPlanItemDto(b.Kind.ToString(), b.Label, null, 0, 0, 0, b.StartColumn ?? -1, Math.Max(1, b.Cells), 1)
                { HoldsCodes = b.HoldsRackCodes!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) })
            .ToList();
        allBlocks = allBlocks.Where(b => b.Kind != FloorLayoutBlockKind.StripLabel).ToList();
        var blocks = allBlocks.Where(b => b.Section == FloorLayoutSection.Plan && b.StartColumn is null or > 0).ToList();
        // Blocks in the west staging strip beside a row (StartColumn 0 / -1): drawn over the strip, not part of the row's left-to-right run.
        var stripBlocks = allBlocks.Where(b => b.Section == FloorLayoutSection.Plan && b.StartColumn is <= 0).ToList();

        // A floor area crossed by the gangway: its locations before it, then the gangway's cells, then the rest.
        int CrossedAfter(int? after, int columns) => hasGangway && after is > 0 && columns > after ? after.Value : 0;
        var entries = areas
            .Select(a => (Row: a.MapRow!.Value, Order: a.MapOrder ?? int.MaxValue, Tie: a.Code,
                Make: new Func<int, int, FloorPlanItemDto>((row, start) =>
                    new FloorPlanItemDto("Area", a.Code, a.Id, a.FromColumn, a.Columns, row, start,
                        a.Columns + (hasGangway && a.MapGangwayAfter is > 0 ? gangwayCells : 0), 1,
                        CrossedAfter(a.MapGangwayAfter, a.Columns)))))
            .Concat(blocks.Select(b => (Row: b.MapRow, Order: b.MapOrder ?? int.MaxValue, Tie: b.Label,
                Make: new Func<int, int, FloorPlanItemDto>((row, start) =>
                    new FloorPlanItemDto(b.Kind.ToString(), b.Label, null, 0, 0, row, start, Math.Max(0, b.Cells), Math.Max(1, b.RowSpan))))))
            .ToList();

        var rowNumbers = entries.Select(e => e.Row).Concat(stripBlocks.Select(b => b.MapRow)).Distinct().Order().Select((mapRow, index) => (mapRow, index: index + 1)).ToDictionary(x => x.mapRow, x => x.index);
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
        items.AddRange(stripBlocks.Select(b => new FloorPlanItemDto(b.Kind.ToString(), b.Label, null, 0, 0, rowNumbers[b.MapRow], b.StartColumn!.Value,
            Math.Clamp(b.Cells, 1, b.StartColumn == 0 ? 1 : 2), Math.Max(1, b.RowSpan))));
        var placed = areas.Select(a => a.Id).ToHashSet();

        // The south section: the warehouse's annex blocks, under its anchor area; storage blocks hold the racks named in them.
        IReadOnlyList<FloorPlanItemDto>? annex = null;
        var anchor = layout?.MapAnnexBelowArea is { Length: > 0 } anchorCode
            ? items.FirstOrDefault(i => i.IsArea && FloorPlanDto.SameArea(i.Label, anchorCode))
            : null;
        var annexBlocks = allBlocks.Where(b => b.Section == FloorLayoutSection.Annex).OrderBy(b => b.MapRow).ThenBy(b => b.MapOrder ?? int.MaxValue).ToList();
        if (anchor is not null && annexBlocks.Count > 0)
        {
            static List<string>? Codes(string? list) => string.IsNullOrWhiteSpace(list) ? null
                : list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var cageCodes = annexBlocks.SelectMany(b => Codes(b.HoldsRackCodes) ?? []).ToList();
            var cages = cageCodes.Count == 0 ? [] : await db.Racks.AsNoTracking()
                .Where(r => r.WarehouseId == request.WarehouseId && r.IsActive && !r.IsSystem && cageCodes.Contains(r.Code))
                .Select(r => new { r.Id, r.Code, r.FromColumn, r.Columns })
                .ToListAsync(cancellationToken);
            var byCode = cages.ToDictionary(c => c.Code, StringComparer.OrdinalIgnoreCase);
            annex = annexBlocks.Select(b =>
                {
                    var holds = Codes(b.HoldsRackCodes);
                    var item = new FloorPlanItemDto(b.Kind.ToString(), b.Label, null, 0, 0, b.MapRow, b.StartColumn ?? 1, Math.Max(0, b.Cells), Math.Max(1, b.RowSpan))
                        { HoldsCodes = holds, Vertical = b.Vertical };
                    return holds is null ? item : item with
                    {
                        // Racks not set up yet are left out; the block is then drawn empty.
                        Inner = holds.Where(byCode.ContainsKey).Select(code => byCode[code])
                            .Select(r => new FloorPlanItemDto("Area", r.Code, r.Id, r.FromColumn, r.Columns, item.Row, item.StartColumn, item.Cells, 1))
                            .ToList()
                    };
                })
                .ToList();
            placed.UnionWith(cages.Select(c => c.Id));
        }

        return new FloorPlanDto(request.WarehouseId, rowNumbers.Count, totalCells, items, placed, annex)
        {
            GangwayAfterColumn = hasGangway ? layout!.MapGangwayAfterColumn!.Value : FloorPlanDto.NoGangway,
            GangwayCells = gangwayCells,
            AnnexBelowArea = annex is null ? null : layout!.MapAnnexBelowArea,
            StripLabels = stripLabels,
            AnnexColumnsBeforeGangway = anchor?.GangwayAfter ?? 0,
            AnnexRows = annex is null || annex.Count == 0 ? 0 : annex.Max(i => i.Row + Math.Max(1, i.RowSpan) - 1),
        };
    }
}
