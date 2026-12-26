using System.Text.Json.Serialization;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Racks.Queries;

// The Warehouse 3D view (web page and mobile app run the same viewer). Property names are kept short because the whole warehouse
// (about 6,500 locations) travels in one response.

/// <summary>One plan row, north (first) to south (last). <see cref="K"/>: "floor" (floor areas), "gangway", "block" (cage / free
/// area / office only), "rack" (one rack row) or "aisle" (the aisle in front of a rack row).</summary>
public sealed record W3dRowDto(string K, string L);

/// <summary>A rack or floor area: its plan row and first / last cell, levels and whether it is a floor area.</summary>
public sealed record W3dStripDto(int Id, string C, bool F, int R, int X0, int X1, int Lv);

/// <summary>A block (Gangway, FreeArea, Cage, Office, Canteen, Washroom, Charging, Exit, Other): plan row, rows tall, first cell and width
/// in cells (fractions south of F-01, where blocks follow F-01's locations). <see cref="H"/>: it holds storage locations (the aerosol
/// cages); those locations carry their own place inside it.</summary>
public sealed record W3dBlockDto(string K, string L, int R, int Rs, double X, double W,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool H = false);

/// <summary>One material + PKM in a location. <see cref="K"/>: "S" in stock, "R" reserved (GIT-IN, put-away not submitted),
/// "W" waiting to be picked (GIT-OUT). <see cref="S"/> is the material's pallet size at this location (boxes per pallet).</summary>
public sealed record W3dItemDto(long M, string D, string P, decimal B, string K, int S);

/// <summary>
/// One location. X = plan cell (its centre; a fraction for F-01, whose floor locations are narrower or wider than a rack column),
/// Wd = width in cells when it is not 1, R = plan row, Lv = level (1 = ground). Locations inside a block (aerosol cage rows) also carry
/// Rs = the block's rows, Zf / Df = start and depth as fractions of the block's depth, north to south. Fill / age / status: value text and heatmap band
/// (-1 inactive, 0 empty, 1 to 5 green to red), exactly as the Warehouse Heatmap shows them. Z / T index into the zone and type lists.
/// </summary>
public sealed record W3dLocationDto(
    int Id, string C, int Rk, double X, int R, int Lv, bool F, bool A, int Mp, int Pu, decimal B, decimal Fp,
    int Fb, string Ft, int Ab, string At, int Sb, string St, int Z, int T,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<W3dItemDto>? It,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Gi,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Go,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Wd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Rs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Zf = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Df = null);

/// <summary>A machine of the warehouse parked in its charging area: N = name, M = 3D model (reach, walkie, rider, hand).</summary>
public sealed record W3dEquipmentDto(string N, string M);

public sealed record Warehouse3DDto(
    int WarehouseId, string WarehouseName, DateTimeOffset AsOfUtc, int Cells, int MaxLevel, int GangwayAfter, int GangwayCells,
    IReadOnlyList<W3dRowDto> Rows, IReadOnlyList<W3dStripDto> Strips, IReadOnlyList<W3dBlockDto> Blocks, IReadOnlyList<W3dLocationDto> Locations,
    IReadOnlyList<string> Zones, IReadOnlyList<string> Types,
    IReadOnlyList<HeatmapLegendDto> FillLegend, IReadOnlyList<HeatmapLegendDto> AgeLegend, IReadOnlyList<HeatmapLegendDto> StatusLegend,
    IReadOnlyList<W3dEquipmentDto>? Equipment = null, string? WarehouseCode = null);

/// <summary>
/// Everything the Warehouse 3D view draws, from the same sources as the Warehouse Heatmap: the floor plan (<see cref="GetFloorPlanQuery"/>),
/// the shared rack row order (<see cref="WarehouseRackRows"/>), and fill, contents, GIT-IN and GIT-OUT from <see cref="LocationFill"/>.
/// The building runs north to south as on the heatmap: the floor plan down to the row before the office, then the rack rows (Q at the
/// top, A at the bottom, an aisle in front of each), then F-01 beside the office. Read-only.
/// </summary>
public sealed record GetWarehouse3DQuery(int WarehouseId) : IRequest<Warehouse3DDto>;

public sealed class GetWarehouse3DHandler(IApplicationDbContext db, IWarehouseAccessService access, IDateTimeProvider clock)
    : IRequestHandler<GetWarehouse3DQuery, Warehouse3DDto>
{
    /// <summary>Depth of the gangway between two cage rows, as a share of one cage row's depth.</summary>
    private const double CageGangwayShare = 0.55;

    /// <summary>The viewer's staging strip width (4 m) in cells (1.35 m): blocks south of F-01 may reach into the west strip.</summary>
    private const double StagingCells = 4.0 / 1.35;

    public async Task<Warehouse3DDto> Handle(GetWarehouse3DQuery request, CancellationToken cancellationToken)
    {
        if (!await access.HasAccessAsync(request.WarehouseId, cancellationToken))
        {
            throw new UnauthorizedAccessException("This warehouse is not assigned to you.");
        }

        var warehouse = await db.Warehouses.AsNoTracking().Where(w => w.Id == request.WarehouseId).Select(w => new { w.Name, w.Code }).FirstOrDefaultAsync(cancellationToken);
        var warehouseName = warehouse?.Name ?? $"Warehouse {request.WarehouseId}";
        var plan = await new GetFloorPlanHandler(db, access).Handle(new GetFloorPlanQuery(request.WarehouseId), cancellationToken);
        var fill = await LocationFill.LoadAsync(db, request.WarehouseId, cancellationToken);
        var positions = (await db.PalletPositions.AsNoTracking()
                .Include(p => p.Rack)
                .Include(p => p.LocationType)
                .Include(p => p.ZoneType)
                .Where(p => p.Rack.WarehouseId == request.WarehouseId && !p.IsVirtual && p.Rack.IsActive)
                .ToListAsync(cancellationToken))
            .Where(p => !StorageRules.IsSystemLocation(p))
            .ToList();

        var floorRackIds = positions.Where(p => fill.Rules.IsMixed(p)).Select(p => p.RackId).ToHashSet();
        var byRack = positions.GroupBy(p => p.RackId).ToDictionary(g => g.Key, g => g.ToList());

        // ---- Layout: plan rows (north part), rack rows, plan rows from the office row down. ----
        var rows = new List<W3dRowDto>();
        var planRowMap = new Dictionary<int, int>();
        var officeRow = plan.Items.Where(i => i.Kind == nameof(FloorLayoutBlockKind.Office)).Select(i => (int?)i.Row).Min();

        void AddPlanRows(int from, int to)
        {
            for (var row = from; row <= to; row++)
            {
                var items = plan.Items.Where(i => i.Row == row).ToList();
                var kind = items.Any(i => i.IsArea) ? "floor"
                    : items.Count > 0 && items.All(i => i.Kind == nameof(FloorLayoutBlockKind.Gangway)) ? "gangway"
                    : "block";
                planRowMap[row] = rows.Count;
                rows.Add(new W3dRowDto(kind, string.Join(" · ", items.Where(i => i.IsArea || !string.IsNullOrWhiteSpace(i.Label)).Select(i => i.Label))));
            }
        }

        var rackRows = WarehouseRackRows.Order(
            byRack.Keys.Where(id => !floorRackIds.Contains(id)).Select(id => byRack[id][0].Rack)
                .OrderBy(r => r.MapRow ?? int.MaxValue).ThenBy(r => r.MapOrder ?? int.MaxValue).ThenBy(r => r.Code, StringComparer.Ordinal),
            r => r.Code, r => string.IsNullOrWhiteSpace(r.Name) ? r.Code : r.Name, r => r.MapRow, r => r.MapOrder);

        var cellOf = new Dictionary<int, (double X, int Row)>();
        var widthOf = new Dictionary<int, double>();
        var inBlock = new Dictionary<int, (int Rs, double Zf, double Df)>();
        // F-01's locations in cells (left edge of a location, 0-based, and its width), for the blocks south of it.
        Func<int, (double Edge, double Width)> f01Location = column => (column - 1, 1);
        (double Edge, double Width) AnnexColumn(int column) =>
            column <= 0 ? (column == 0 ? -StagingCells / 2 : -StagingCells, StagingCells / 2) : f01Location(column);
        var strips = new List<W3dStripDto>();

        void AddRackRows()
        {
            foreach (var rackRow in rackRows)
            {
                if (rows.Count > 0 && rows[^1].K is not ("gangway" or "aisle"))
                {
                    rows.Add(new W3dRowDto("aisle", string.Empty));
                }

                var rowIndex = rows.Count;
                rows.Add(new W3dRowDto("rack", string.Join(", ", rackRow.Select(r => r.Code))));
                // Racks run on without gaps (column 1, 2, 3 ... across A, A1 and so on); the warehouse's cross gangway (if it has
                // one) is after its gangway column, in line with the gangway through the floor areas, as on the heatmap.
                var drawn = 0;
                foreach (var rack in rackRow)
                {
                    var rackPositions = byRack[rack.Id];
                    var columns = rackPositions.Select(p => p.Column).Distinct().Order().ToList();
                    var first = int.MaxValue;
                    var last = 0;
                    foreach (var column in columns)
                    {
                        var x = 1 + drawn + (drawn >= plan.GangwayAfterColumn ? plan.GangwayCells : 0);
                        foreach (var p in rackPositions.Where(p => p.Column == column))
                        {
                            cellOf[p.Id] = (x, rowIndex);
                        }

                        first = Math.Min(first, x);
                        last = Math.Max(last, x);
                        drawn++;
                    }

                    if (columns.Count > 0)
                    {
                        strips.Add(new W3dStripDto(rack.Id, rack.Code, false, rowIndex, first, last, rackPositions.Max(p => p.Level)));
                    }
                }
            }

            if (rackRows.Count > 0)
            {
                rows.Add(new W3dRowDto("aisle", string.Empty));
            }
        }

        var planRowNumbers = plan.Items.Select(i => i.Row).Distinct().Order().ToList();
        if (officeRow is { } office)
        {
            AddPlanRows(1, office - 1);
            AddRackRows();
            AddPlanRows(office, plan.TotalRows);
        }
        else
        {
            AddRackRows();
            if (planRowNumbers.Count > 0)
            {
                AddPlanRows(1, plan.TotalRows);
            }
        }

        // The warehouse's south section, row by row: a row of only full-width gangways is a gangway, a row of only exits is a wall
        // with doors ("edge"), anything else a row of rooms and areas.
        var annexRowMap = new Dictionary<int, int>();
        if (plan.Annex is { Count: > 0 } annexItems)
        {
            for (var annexRow = 1; annexRow <= plan.AnnexRows; annexRow++)
            {
                var own = annexItems.Where(i => i.Row == annexRow).ToList();
                var kind = own.Count > 0 && own.All(i => i.Kind == nameof(FloorLayoutBlockKind.Gangway) && i.Cells == 0) ? "gangway"
                    : own.Count > 0 && own.All(i => i.Kind == nameof(FloorLayoutBlockKind.Exit)) ? "edge"
                    : "block";
                annexRowMap[annexRow] = rows.Count;
                rows.Add(new W3dRowDto(kind, string.Empty));
            }
        }

        // F-01 / F-02 lie along the nearest rack row (A south of the racks, Q north of them) and end where that row ends.
        var rackRowIndexes = rows.Select((r, i) => (r, i)).Where(x => x.r.K == "rack").Select(x => x.i).ToList();
        double RackRowEnd(int planRowIndex)
        {
            if (rackRowIndexes.Count == 0) return 0;
            var nearest = rackRowIndexes.OrderBy(i => Math.Abs(i - planRowIndex)).First();
            return cellOf.Values.Where(c => c.Row == nearest).Select(c => c.X).DefaultIfEmpty(0).Max();
        }

        // Floor areas on the plan: one cell per location; areas crossed by the warehouse's gangway split around it.
        foreach (var item in plan.Items.Where(i => i.IsArea && i.RackId is not null))
        {
            if (!byRack.TryGetValue(item.RackId!.Value, out var areaPositions))
            {
                continue;
            }

            var rowIndex = planRowMap[item.Row];
            var lastCell = item.StartColumn + item.Cells - 1;
            if (item.GangwayAfter > 0)
            {
                var rackMaxX = RackRowEnd(rowIndex);
                // F-01 / F-02: the locations before the gangway share rack columns 1 to 27, the rest share the rack columns after it.
                var racksBefore = plan.GangwayAfterColumn;
                var rightStart = item.StartColumn + racksBefore + plan.GangwayCells;
                var rackEnd = rackMaxX > 0 ? (int)rackMaxX : item.StartColumn + item.Columns + plan.GangwayCells - 1;
                var rightCells = Math.Max(1, rackEnd - rightStart + 1);
                var before = item.GangwayAfter;
                var after = Math.Max(1, item.Columns - before);
                var leftWidth = (double)racksBefore / before;
                var rightWidth = (double)rightCells / after;
                foreach (var p in areaPositions)
                {
                    var offset = p.Column - item.FirstColumn;
                    var (start, index, width) = offset < before ? (item.StartColumn, offset, leftWidth) : (rightStart, offset - before, rightWidth);
                    cellOf[p.Id] = (Math.Round(start - 0.5 + (index + 0.5) * width, 4), rowIndex);
                    widthOf[p.Id] = Math.Round(width, 4);
                }

                lastCell = rightStart + rightCells - 1;
                if (plan.AnnexBelowArea is not null && FloorPlanDto.SameArea(item.Label, plan.AnnexBelowArea))
                {
                    var (leftStart, rightFrom) = (item.StartColumn, rightStart);
                    f01Location = column => column <= before
                        ? (leftStart - 1 + (column - 1) * leftWidth, leftWidth)
                        : (rightFrom - 1 + (column - before - 1) * rightWidth, rightWidth);
                }
            }
            else
            {
                foreach (var p in areaPositions)
                {
                    cellOf[p.Id] = (item.StartColumn + p.Column - item.FirstColumn, rowIndex);
                }
            }

            strips.Add(new W3dStripDto(item.RackId.Value, item.Label, true, rowIndex, item.StartColumn, lastCell, 1));
        }

        // Floor areas without a Map row: their own rows at the south end, one per area, so nothing is left out.
        foreach (var rackId in floorRackIds.Where(id => !plan.PlacedRackIds.Contains(id)).OrderBy(id => byRack[id][0].Rack.Code, NaturalOrder.Instance))
        {
            var areaPositions = byRack[rackId];
            rows.Add(new W3dRowDto("gangway", string.Empty));
            var rowIndex = rows.Count;
            rows.Add(new W3dRowDto("floor", areaPositions[0].Rack.Code));
            var columns = areaPositions.Select(p => p.Column).Distinct().Order().Select((column, index) => (column, x: index + 1)).ToDictionary(c => c.column, c => c.x);
            foreach (var p in areaPositions)
            {
                cellOf[p.Id] = (columns[p.Column], rowIndex);
            }

            strips.Add(new W3dStripDto(rackId, areaPositions[0].Rack.Code, true, rowIndex, 1, columns.Count, 1));
        }

        var rackWidth = strips.Count == 0 ? 0 : strips.Max(s => s.X1);
        var totalCells = Math.Max(Math.Max(plan.TotalCells, rackWidth), 1);
        var blocks = plan.Items.Where(i => !i.IsArea)
            .Select(i => i.StartColumn <= 0
                // In the west staging strip beside the row (column -1 = its outer half, 0 = its inner half).
                ? new W3dBlockDto(i.Kind, i.Label, planRowMap[i.Row], Math.Max(1, i.RowSpan), Math.Round(1 + (i.StartColumn == 0 ? -StagingCells / 2 : -StagingCells), 4),
                    Math.Round(Math.Max(1, i.Cells) * StagingCells / 2, 4))
                : new W3dBlockDto(i.Kind, i.Label, planRowMap[i.Row], Math.Max(1, i.RowSpan), i.StartColumn,
                    i.Cells == 0 ? totalCells - i.StartColumn + 1 : i.Cells))
            .ToList();

        // The south section: blocks follow the anchor area's locations; the aerosol cages hold their cage rows, a gangway between rows.
        foreach (var item in plan.Annex ?? [])
        {
            var x = Math.Round(AnnexColumn(item.StartColumn).Edge + 1, 4);
            var last = AnnexColumn(item.StartColumn + Math.Max(1, item.Cells) - 1);
            var width = Math.Round(item.Cells == 0 ? totalCells - x + 1 : last.Edge + last.Width + 1 - x, 4);
            var rowIndex = annexRowMap[item.Row];
            var rowSpan = Math.Max(1, item.RowSpan);
            blocks.Add(new W3dBlockDto(item.Kind, item.Label, rowIndex, rowSpan, x, width, item.HoldsCodes is not null));
            var inner = (item.Inner ?? []).Where(r => r.RackId is not null && byRack.ContainsKey(r.RackId.Value)).ToList();
            for (var k = 0; k < inner.Count; k++)
            {
                // Each cage row is 1 share deep (wide, when the rows run north-south), each gangway between rows 0.55 of a share.
                var share = 1 / (inner.Count + (inner.Count - 1) * CageGangwayShare);
                var from = k * share * (1 + CageGangwayShare);
                var cagePositions = byRack[inner[k].RackId!.Value];
                var columns = cagePositions.Select(p => p.Column).Distinct().Order().ToList();
                foreach (var p in cagePositions)
                {
                    var index = columns.IndexOf(p.Column);
                    var along = 1.0 / columns.Count;
                    if (item.Vertical)
                    {
                        cellOf[p.Id] = (Math.Round(x - 0.5 + (from + share / 2) * width, 4), rowIndex);
                        widthOf[p.Id] = Math.Round(share * width, 4);
                        inBlock[p.Id] = (rowSpan, Math.Round(index * along, 4), Math.Round(along, 4));
                    }
                    else
                    {
                        cellOf[p.Id] = (Math.Round(x - 0.5 + (index + 0.5) * along * width, 4), rowIndex);
                        widthOf[p.Id] = Math.Round(along * width, 4);
                        inBlock[p.Id] = (rowSpan, Math.Round(from, 4), Math.Round(share, 4));
                    }
                }
            }
        }

        // Labels on the west staging strip beside the rack rows they name (from the first to the last of those rows).
        foreach (var label in plan.StripLabels)
        {
            var codes = label.HoldsCodes ?? [];
            var at = rows.Select((r, i) => (r, i))
                .Where(x => x.r.K == "rack" && x.r.L.Split(", ").Any(code => codes.Contains(code, StringComparer.OrdinalIgnoreCase)))
                .Select(x => x.i).ToList();
            if (at.Count == 0) continue;
            blocks.Add(new W3dBlockDto(label.Kind, label.Label, at.Min(), at.Max() - at.Min() + 1, Math.Round(1 - StagingCells, 4), Math.Round(StagingCells, 4)));
        }

        // The warehouse's machines, parked in its charging area (only when it has one).
        var equipment = blocks.Any(b => b.K == nameof(FloorLayoutBlockKind.Charging))
            ? await db.WarehouseEquipment.AsNoTracking()
                .Where(e => e.WarehouseId == request.WarehouseId && e.IsActive)
                .OrderBy(e => e.SortOrder).ThenBy(e => e.Id)
                .Select(e => new W3dEquipmentDto(e.Name, e.Model))
                .ToListAsync(cancellationToken)
            : [];

        // ---- Locations: fill, contents by material + PKM, heatmap bands. ----
        var zones = positions.Select(p => p.ZoneType?.DisplayName ?? "-").Distinct().Order().ToList();
        var types = positions.Select(p => p.LocationType?.DisplayName ?? "-").Distinct().Order().ToList();
        var zoneIndex = zones.Select((z, i) => (z, i)).ToDictionary(x => x.z, x => x.i);
        var typeIndex = types.Select((t, i) => (t, i)).ToDictionary(x => x.t, x => x.i);
        var today = clock.Today;
        var locations = new List<W3dLocationDto>(positions.Count);
        foreach (var p in positions.Where(p => cellOf.ContainsKey(p.Id)).OrderBy(p => p.Id))
        {
            var (x, row) = cellOf[p.Id];
            var f = fill.FillOf(p);
            var items = fill.ItemsAt(p.Id);
            var gitIn = fill.GitInReferences.GetValueOrDefault(p.Id);
            var gitOut = fill.GitOutReferences.GetValueOrDefault(p.Id);
            var (_, fillBand, fillText) = GetWarehouseHeatmapHandler.Measure(HeatmapBasis.Fill, p.IsActive, f, items, 0, 0, today, gitIn is not null, gitOut is not null, 30);
            var (_, ageBand, ageText) = GetWarehouseHeatmapHandler.Measure(HeatmapBasis.StockAge, p.IsActive, f, items, 0, 0, today, gitIn is not null, gitOut is not null, 30);
            var (_, statusBand, statusText) = GetWarehouseHeatmapHandler.Measure(HeatmapBasis.Status, p.IsActive, f, items, 0, 0, today, gitIn is not null, gitOut is not null, 30);
            var contents = items
                .GroupBy(i => (i.MaterialId, i.MaterialNumber, i.MfgMonth, i.Kind))
                .OrderBy(g => g.Key.MaterialNumber).ThenBy(g => g.Key.MfgMonth ?? int.MaxValue).ThenBy(g => g.Key.Kind)
                .Select(g => new W3dItemDto(g.Key.MaterialNumber, g.First().MaterialDescription, MfgMonthParser.FormatOrNoPkm(g.Key.MfgMonth),
                    g.Sum(i => i.Boxes), g.Key.Kind switch { LocationItemKind.Reserved => "R", LocationItemKind.WaitingPick => "W", _ => "S" },
                    fill.Rules.PalletSize(g.Key.MaterialId, p)))
                .ToList();
            locations.Add(new W3dLocationDto(p.Id, p.LocationCode, p.RackId, x, row, p.Level, f.IsMixed, p.IsActive, p.MaxPallets, f.PalletsUsed,
                f.Boxes, Math.Round(f.FillPercent, 1), fillBand, fillText, ageBand, ageText, statusBand, statusText,
                zoneIndex[p.ZoneType?.DisplayName ?? "-"], typeIndex[p.LocationType?.DisplayName ?? "-"],
                contents.Count == 0 ? null : contents, gitIn is { Count: > 0 } ? gitIn : null, gitOut is { Count: > 0 } ? gitOut : null,
                widthOf.TryGetValue(p.Id, out var width) ? width : null,
                inBlock.TryGetValue(p.Id, out var place) ? place.Rs : null, inBlock.ContainsKey(p.Id) ? place.Zf : null,
                inBlock.ContainsKey(p.Id) ? place.Df : null));
        }

        return new Warehouse3DDto(request.WarehouseId, warehouseName, clock.UtcNow, totalCells, positions.Count == 0 ? 1 : positions.Max(p => p.Level),
            plan.HasGangway ? plan.GangwayAfterColumn : 0, plan.HasGangway ? plan.GangwayCells : 0, rows, strips, blocks, locations, zones, types,
            GetWarehouseHeatmapHandler.Legend(HeatmapBasis.Fill, 0), GetWarehouseHeatmapHandler.Legend(HeatmapBasis.StockAge, 0),
            GetWarehouseHeatmapHandler.Legend(HeatmapBasis.Status, 0), equipment, warehouse?.Code);
    }
}
