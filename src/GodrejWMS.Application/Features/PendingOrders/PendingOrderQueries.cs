using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.PendingOrders;

/// <summary>How urgently a waiting inward truck should be unloaded.</summary>
public enum InwardPriority
{
    Normal = 0,
    /// <summary>A line without PKM carries a material that is short for a pending pull-out (matched by material code alone).</summary>
    Possible = 1,
    /// <summary>A line carries a material that is short in stock for a pending or started pull-out.</summary>
    Priority = 2
}

/// <summary>An inward truck a pull-out waits for: a pending GRN, or a started one whose boxes are still being put away (GIT-IN).</summary>
public sealed record LinkedInwardDto(int Id, string ReferenceNumber, string? VehicleNumber, string? LrNumber, bool IsPending);

/// <summary>A pull-out that waits for a material an inward truck carries, with the boxes stock cannot cover.</summary>
public sealed record LinkedPulloutDto(int Id, string ReferenceNumber, string? VehicleNumber, string? Destination, bool IsPending, decimal ShortBoxes);

/// <summary>Per material of a GRN: the pull-outs that wait for it.</summary>
public sealed record InwardLinkLineDto(long MaterialNumber, string MaterialDescription, IReadOnlyList<LinkedPulloutDto> Pullouts);

/// <summary>Per material of a pull-out that stock cannot cover: the inward trucks it waits for.</summary>
public sealed record PulloutLinkLineDto(long MaterialNumber, string MaterialDescription, decimal ShortBoxes, IReadOnlyList<LinkedInwardDto> Inwards);

public sealed record PendingInwardLineDto(long MaterialNumber, string MaterialDescription, string MfgMonthLabel, decimal QuantityBoxes, bool IsShortForPullout);

/// <summary>One uploaded GRN waiting for Initiate Unloading.</summary>
public sealed record PendingInwardDto(
    int Id, string ReferenceNumber, DateTimeOffset CreatedAt, int WarehouseId, string WarehouseName,
    string? VehicleNumber, string? LrNumber, string? ReceivedFrom, bool IsPkmless, int LineCount, decimal TotalBoxes,
    InwardPriority Priority, IReadOnlyList<string> PriorityMaterials, IReadOnlyList<string> NeededByPullouts,
    IReadOnlyList<PendingInwardLineDto> Lines, IReadOnlyList<LinkedPulloutDto> NeededBy);

public sealed record PendingPulloutLineDto(
    long MaterialNumber, string MaterialDescription, string? PlantName, decimal RequestedBoxes,
    /// <summary>Boxes of this line that today's stock cannot cover (after pull-outs already started and pending pull-outs uploaded earlier).</summary>
    decimal ShortBoxes,
    /// <summary>Inward trucks (pending or still being unloaded) that carry this material.</summary>
    IReadOnlyList<string> WaitingForTrucks,
    /// <summary>The same trucks with their vehicle and LR numbers.</summary>
    IReadOnlyList<LinkedInwardDto> Trucks);

/// <summary>One uploaded pull-out waiting for Initiate Loading, with a preview of which lines would wait for an inward truck.</summary>
public sealed record PendingPulloutDto(
    int Id, string ReferenceNumber, DateTimeOffset CreatedAt, int WarehouseId, string WarehouseName,
    string? VehicleNumber, IReadOnlyList<string> Destinations, string? ClientIndentNumber, int LineCount, decimal TotalBoxes,
    decimal ShortBoxes, IReadOnlyList<PendingPulloutLineDto> Lines);

/// <summary>Pending Inward: uploaded GRNs not initiated yet. Trucks carrying a material that is short for a pull-out come first.</summary>
[RequiresPermission(PermissionKeys.Inward.ViewPending)]
public sealed record GetPendingInwardQuery(string? Search = null) : IRequest<IReadOnlyList<PendingInwardDto>>;

/// <summary>Pending Pull-out: uploaded pull-outs not initiated yet, oldest first, with the truck-dependent preview.</summary>
[RequiresPermission(PermissionKeys.Pullout.ViewPending)]
public sealed record GetPendingPulloutsQuery(string? Search = null) : IRequest<IReadOnlyList<PendingPulloutDto>>;

/// <summary>The pull-outs waiting for this GRN's materials (while it is pending or its boxes are still being put away).</summary>
public sealed record GetInwardLinksQuery(int InwardTransactionId) : IRequest<IReadOnlyList<InwardLinkLineDto>>;

/// <summary>The inward trucks this pull-out waits for, per material that stock cannot cover.</summary>
public sealed record GetPulloutLinksQuery(int PulloutTransactionId) : IRequest<IReadOnlyList<PulloutLinkLineDto>>;

internal static class PendingDemand
{
    /// <summary>Good boxes on the shelf per warehouse + material: book stock the pick allocator can reach, less GIT-IN boxes (a started GRN not
    /// put away yet), the same split the stock screens make. Pull-outs already started have been deducted from the books. A pull-out needing
    /// GIT-IN boxes waits for that truck's put-away.</summary>
    public static async Task<Dictionary<(int WarehouseId, int MaterialId), decimal>> OnHandAsync(
        IApplicationDbContext db, IReadOnlyCollection<int> materialIds, CancellationToken cancellationToken)
    {
        var cells = await db.StockBatches.AsNoTracking()
            .Where(b => materialIds.Contains(b.MaterialId) && b.StockSubtypeId == LocationSubtypeIds.Good && b.QuantityBoxes > 0
                && b.PalletPosition.IsActive && b.PalletPosition.LocationSubtypeId == LocationSubtypeIds.Good
                && b.PalletPosition.ZoneTypeId != ZoneTypeIds.Git)
            .GroupBy(b => new { b.PalletPosition.Rack.WarehouseId, b.MaterialId, b.MfgMonth, b.PalletPositionId })
            .Select(g => new { g.Key.WarehouseId, g.Key.MaterialId, g.Key.MfgMonth, g.Key.PalletPositionId, Boxes = g.Sum(b => b.QuantityBoxes) })
            .ToListAsync(cancellationToken);
        var gitIn = await StockMaster.StockFlowStatus.PendingPutawayByCellAsync(db, null, cancellationToken);
        return cells
            .GroupBy(c => (c.WarehouseId, c.MaterialId))
            .ToDictionary(g => g.Key, g => g.Sum(c => c.Boxes - Math.Min(c.Boxes, gitIn.GetValueOrDefault((c.MaterialId, c.MfgMonth, c.PalletPositionId)))));
    }

    public sealed record PulloutNeed(int PulloutId, string ReferenceNumber, DateTimeOffset CreatedAt, int WarehouseId, int MaterialId, decimal Boxes, bool Started,
        string? VehicleNumber = null, string? Destination = null);

    /// <summary>What pull-outs still need per material: every line of a pending pull-out, and the part of a started one that could not be picked.</summary>
    public static async Task<List<PulloutNeed>> PulloutNeedsAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var pending = await db.PulloutTransactionLines.AsNoTracking()
            .Where(l => !l.PulloutTransaction.IsRejected && l.PulloutTransaction.Status == OrderStatus.Draft)
            .Select(l => new PulloutNeed(l.PulloutTransactionId, l.PulloutTransaction.ReferenceNumber, l.PulloutTransaction.CreatedAt,
                l.PulloutTransaction.WarehouseId, l.MaterialId, l.RequestedQuantityBoxes, false, l.PulloutTransaction.VehicleNumber, l.PlantName))
            .ToListAsync(cancellationToken);
        var startedShort = await db.PulloutTransactionLines.AsNoTracking()
            .Where(l => !l.PulloutTransaction.IsRejected && l.PulloutTransaction.Status == OrderStatus.Started
                && l.PulloutTransaction.IsConfirmed && l.PulloutTransaction.ConfirmedAt == null
                && l.PickedQuantityBoxes < l.RequestedQuantityBoxes)
            .Select(l => new PulloutNeed(l.PulloutTransactionId, l.PulloutTransaction.ReferenceNumber, l.PulloutTransaction.CreatedAt,
                l.PulloutTransaction.WarehouseId, l.MaterialId, l.RequestedQuantityBoxes - l.PickedQuantityBoxes, true, l.PulloutTransaction.VehicleNumber, l.PlantName))
            .ToListAsync(cancellationToken);
        return [.. startedShort, .. pending];
    }

    /// <summary>Per pending pull-out line, the boxes today's stock cannot cover. Stock is handed out to the started pull-outs' shortfall first
    /// (they are already being worked), then to pending pull-outs in upload order - so two pending pull-outs are never both promised the same boxes.</summary>
    public static Dictionary<(int PulloutId, int MaterialId), decimal> ShortByPendingLine(
        IReadOnlyList<PulloutNeed> needs, Dictionary<(int WarehouseId, int MaterialId), decimal> onHand)
    {
        var left = new Dictionary<(int, int), decimal>(onHand);
        var shortBy = new Dictionary<(int PulloutId, int MaterialId), decimal>();
        // A started pull-out's shortfall is not covered by the books (FIFO already took all it could): it only marks the material as short.
        foreach (var need in needs.Where(n => n.Started))
        {
            shortBy[(need.PulloutId, need.MaterialId)] = shortBy.GetValueOrDefault((need.PulloutId, need.MaterialId)) + need.Boxes;
        }

        foreach (var need in needs.Where(n => !n.Started).OrderBy(n => n.CreatedAt).ThenBy(n => n.PulloutId))
        {
            var key = (need.WarehouseId, need.MaterialId);
            var available = left.GetValueOrDefault(key);
            var covered = Math.Min(available, need.Boxes);
            left[key] = available - covered;
            if (need.Boxes > covered)
            {
                shortBy[(need.PulloutId, need.MaterialId)] = shortBy.GetValueOrDefault((need.PulloutId, need.MaterialId)) + need.Boxes - covered;
            }
        }

        return shortBy;
    }

    /// <summary>Per warehouse + material, the pull-outs short of it (pending first-come order, then started), with the boxes stock cannot cover.</summary>
    public static async Task<Dictionary<(int WarehouseId, int MaterialId), List<LinkedPulloutDto>>> ShortPulloutsAsync(
        IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var needs = await PulloutNeedsAsync(db, cancellationToken);
        var onHand = await OnHandAsync(db, needs.Select(n => n.MaterialId).Distinct().ToList(), cancellationToken);
        var shortBy = ShortByPendingLine(needs, onHand);
        return needs
            .GroupBy(n => (n.WarehouseId, n.MaterialId, n.PulloutId))
            .Select(g => new { g.Key, First = g.OrderBy(n => n.CreatedAt).First(), Short = shortBy.GetValueOrDefault((g.Key.PulloutId, g.Key.MaterialId)) })
            .Where(x => x.Short > 0)
            .GroupBy(x => (x.Key.WarehouseId, x.Key.MaterialId))
            .ToDictionary(g => g.Key, g => g
                .OrderBy(x => x.First.CreatedAt).ThenBy(x => x.Key.PulloutId)
                .Select(x => new LinkedPulloutDto(x.Key.PulloutId, x.First.ReferenceNumber, x.First.VehicleNumber, x.First.Destination, !x.First.Started, x.Short))
                .ToList());
    }

    /// <summary>Per warehouse + material, the inward trucks bringing it: pending GRNs, and started GRNs with boxes still being put away (GIT-IN).</summary>
    public static async Task<Dictionary<(int WarehouseId, int MaterialId), List<LinkedInwardDto>>> TrucksAsync(
        IApplicationDbContext db, IReadOnlyCollection<int> materialIds, CancellationToken cancellationToken)
    {
        var pending = await db.InwardTransactionLines.AsNoTracking()
            .Where(l => materialIds.Contains(l.MaterialId) && !l.InwardTransaction.IsRejected && l.InwardTransaction.Status == OrderStatus.Draft)
            .Select(l => new { l.InwardTransaction.WarehouseId, l.MaterialId, l.InwardTransactionId, l.InwardTransaction.ReferenceNumber,
                l.InwardTransaction.VehicleNumber, l.InwardTransaction.LrNumber, l.InwardTransaction.CreatedAt, IsPending = true })
            .ToListAsync(cancellationToken);
        var unloading = await OpenPutaways(db)
            .Where(p => materialIds.Contains(p.InwardTransactionLine.MaterialId))
            .Select(p => new { p.InwardTransactionLine.InwardTransaction.WarehouseId, p.InwardTransactionLine.MaterialId, p.InwardTransactionLine.InwardTransactionId,
                p.InwardTransactionLine.InwardTransaction.ReferenceNumber, p.InwardTransactionLine.InwardTransaction.VehicleNumber,
                p.InwardTransactionLine.InwardTransaction.LrNumber, p.InwardTransactionLine.InwardTransaction.CreatedAt, IsPending = false })
            .ToListAsync(cancellationToken);
        return unloading.Concat(pending)
            .GroupBy(t => (t.WarehouseId, t.MaterialId))
            .ToDictionary(g => g.Key, g => g
                .GroupBy(t => t.InwardTransactionId).Select(t => t.First())
                // Trucks already unloading arrive first, then pending trucks in upload order.
                .OrderBy(t => t.IsPending).ThenBy(t => t.CreatedAt)
                .Select(t => new LinkedInwardDto(t.InwardTransactionId, t.ReferenceNumber, t.VehicleNumber, t.LrNumber, t.IsPending))
                .ToList());
    }

    /// <summary>Put-aways of a started GRN whose boxes are not on the shelf yet (GIT-IN).</summary>
    public static IQueryable<InwardPutaway> OpenPutaways(IApplicationDbContext db) =>
        db.InwardPutaways.AsNoTracking()
            .Where(p => p.IsConfirmed && !p.IsPickerPlaced && !p.IsExcludedLocked && p.ExcludedLocation == null && p.QuantityBoxes > 0
                && !p.InwardTransactionLine.InwardTransaction.IsRejected && p.InwardTransactionLine.InwardTransaction.PostedAt != null);
}

public sealed class GetPendingInwardHandler(IApplicationDbContext db) : IRequestHandler<GetPendingInwardQuery, IReadOnlyList<PendingInwardDto>>
{
    public async Task<IReadOnlyList<PendingInwardDto>> Handle(GetPendingInwardQuery request, CancellationToken cancellationToken)
    {
        var query = db.InwardTransactions.AsNoTracking().Where(t => !t.IsRejected && t.Status == OrderStatus.Draft);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(t => t.ReferenceNumber.Contains(term)
                || (t.VehicleNumber != null && t.VehicleNumber.Contains(term))
                || (t.LrNumber != null && t.LrNumber.Contains(term))
                || (t.ReceivedFrom != null && t.ReceivedFrom.Contains(term))
                || t.Lines.Any(l => l.Material.MaterialNumber.ToString().Contains(term) || l.Material.Description.Contains(term)));
        }

        var orders = await query
            .Select(t => new
            {
                t.Id, t.ReferenceNumber, t.CreatedAt, t.WarehouseId, WarehouseName = t.Warehouse.Name,
                t.VehicleNumber, t.LrNumber, t.ReceivedFrom, t.IsPkmless,
                Lines = t.Lines.Select(l => new { l.MaterialId, l.Material.MaterialNumber, l.Material.Description, l.MfgMonth, l.RequestedQuantityBoxes }).ToList()
            })
            .ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return [];
        }

        // Which materials pull-outs are short of, per warehouse, and which pull-outs need them.
        var shortPullouts = await PendingDemand.ShortPulloutsAsync(db, cancellationToken);

        return orders
            .Select(o =>
            {
                var lines = o.Lines.Select(l => new PendingInwardLineDto(
                    l.MaterialNumber, l.Description, l.MfgMonth is { } pkm ? MfgMonthParser.Format(pkm) : "No PKM", l.RequestedQuantityBoxes,
                    shortPullouts.ContainsKey((o.WarehouseId, l.MaterialId)))).ToList();
                var neededBy = o.Lines
                    .SelectMany(l => shortPullouts.GetValueOrDefault((o.WarehouseId, l.MaterialId)) ?? [])
                    .GroupBy(p => p.Id).Select(g => g.First() with { ShortBoxes = g.Sum(p => p.ShortBoxes) })
                    .OrderBy(p => p.ReferenceNumber, StringComparer.Ordinal).ToList();
                var shortLines = o.Lines.Where(l => shortPullouts.ContainsKey((o.WarehouseId, l.MaterialId))).ToList();
                var priority = shortLines.Count == 0 ? InwardPriority.Normal
                    : shortLines.Any(l => l.MfgMonth != null) ? InwardPriority.Priority
                    : InwardPriority.Possible;
                return new PendingInwardDto(
                    o.Id, o.ReferenceNumber, o.CreatedAt,
                    o.WarehouseId, o.WarehouseName, o.VehicleNumber, o.LrNumber, o.ReceivedFrom, o.IsPkmless,
                    o.Lines.Count, o.Lines.Sum(l => l.RequestedQuantityBoxes), priority,
                    shortLines.Select(l => $"{l.MaterialNumber} {l.Description}").Distinct().ToList(),
                    neededBy.Select(p => p.ReferenceNumber).ToList(), lines, neededBy);
            })
            .OrderByDescending(o => o.Priority)
            .ThenBy(o => o.CreatedAt)
            .ToList();
    }
}

public sealed class GetPendingPulloutsHandler(IApplicationDbContext db) : IRequestHandler<GetPendingPulloutsQuery, IReadOnlyList<PendingPulloutDto>>
{
    public async Task<IReadOnlyList<PendingPulloutDto>> Handle(GetPendingPulloutsQuery request, CancellationToken cancellationToken)
    {
        var query = db.PulloutTransactions.AsNoTracking().Where(t => !t.IsRejected && t.Status == OrderStatus.Draft);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(t => t.ReferenceNumber.Contains(term)
                || (t.VehicleNumber != null && t.VehicleNumber.Contains(term))
                || (t.ClientIndentNumber != null && t.ClientIndentNumber.Contains(term))
                || t.Lines.Any(l => (l.PlantName != null && l.PlantName.Contains(term))
                    || l.Material.MaterialNumber.ToString().Contains(term) || l.Material.Description.Contains(term)));
        }

        var orders = await query
            .Select(t => new
            {
                t.Id, t.ReferenceNumber, t.CreatedAt, t.WarehouseId, WarehouseName = t.Warehouse.Name,
                t.VehicleNumber, t.ClientIndentNumber,
                Lines = t.Lines.Select(l => new { l.MaterialId, l.Material.MaterialNumber, l.Material.Description, l.PlantName, l.RequestedQuantityBoxes }).ToList()
            })
            .ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return [];
        }

        var needs = await PendingDemand.PulloutNeedsAsync(db, cancellationToken);
        var onHand = await PendingDemand.OnHandAsync(db, needs.Select(n => n.MaterialId).Distinct().ToList(), cancellationToken);
        var shortBy = PendingDemand.ShortByPendingLine(needs, onHand);

        // Inward trucks that will bring a material: pending GRNs, and started GRNs with boxes still on the vehicle (GIT-IN).
        var materialIds = orders.SelectMany(o => o.Lines.Select(l => l.MaterialId)).Distinct().ToList();
        var trucks = await PendingDemand.TrucksAsync(db, materialIds, cancellationToken);

        return orders
            .OrderBy(o => o.CreatedAt).ThenBy(o => o.Id)
            .Select(o =>
            {
                // A material's shortage is shared out over its lines of this pull-out in line order.
                var shortLeft = o.Lines.Select(l => l.MaterialId).Distinct()
                    .ToDictionary(m => m, m => shortBy.GetValueOrDefault((o.Id, m)));
                var lines = o.Lines
                    .OrderByDescending(l => l.RequestedQuantityBoxes)
                    .Select(l =>
                    {
                        var shortBoxes = Math.Min(shortLeft[l.MaterialId], l.RequestedQuantityBoxes);
                        shortLeft[l.MaterialId] -= shortBoxes;
                        var lineTrucks = shortBoxes > 0 ? trucks.GetValueOrDefault((o.WarehouseId, l.MaterialId)) ?? [] : [];
                        return new PendingPulloutLineDto(l.MaterialNumber, l.Description, l.PlantName, l.RequestedQuantityBoxes, shortBoxes,
                            lineTrucks.Select(t => t.ReferenceNumber).ToList(), lineTrucks);
                    })
                    .ToList();
                return new PendingPulloutDto(
                    o.Id, o.ReferenceNumber, o.CreatedAt,
                    o.WarehouseId, o.WarehouseName, o.VehicleNumber,
                    o.Lines.Select(l => l.PlantName).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    o.ClientIndentNumber, o.Lines.Count, o.Lines.Sum(l => l.RequestedQuantityBoxes), lines.Sum(l => l.ShortBoxes), lines);
            })
            .ToList();
    }
}

public sealed class GetInwardLinksHandler(IApplicationDbContext db) : IRequestHandler<GetInwardLinksQuery, IReadOnlyList<InwardLinkLineDto>>
{
    public async Task<IReadOnlyList<InwardLinkLineDto>> Handle(GetInwardLinksQuery request, CancellationToken cancellationToken)
    {
        var order = await db.InwardTransactions.AsNoTracking()
            .Where(t => t.Id == request.InwardTransactionId)
            .Select(t => new { t.WarehouseId, t.IsRejected, t.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (order is null || order.IsRejected)
        {
            return [];
        }

        // A pending GRN brings every line; a started one only the materials still being put away.
        var materials = order.Status == OrderStatus.Draft
            ? await db.InwardTransactionLines.AsNoTracking().Where(l => l.InwardTransactionId == request.InwardTransactionId)
                .Select(l => new { l.MaterialId, l.Material.MaterialNumber, l.Material.Description }).Distinct().ToListAsync(cancellationToken)
            : await PendingDemand.OpenPutaways(db).Where(p => p.InwardTransactionLine.InwardTransactionId == request.InwardTransactionId)
                .Select(p => new { p.InwardTransactionLine.MaterialId, p.InwardTransactionLine.Material.MaterialNumber, p.InwardTransactionLine.Material.Description })
                .Distinct().ToListAsync(cancellationToken);
        if (materials.Count == 0)
        {
            return [];
        }

        var shortPullouts = await PendingDemand.ShortPulloutsAsync(db, cancellationToken);
        return materials
            .Select(m => new InwardLinkLineDto(m.MaterialNumber, m.Description, shortPullouts.GetValueOrDefault((order.WarehouseId, m.MaterialId)) ?? []))
            .Where(l => l.Pullouts.Count > 0)
            .OrderBy(l => l.MaterialNumber)
            .ToList();
    }
}

public sealed class GetPulloutLinksHandler(IApplicationDbContext db) : IRequestHandler<GetPulloutLinksQuery, IReadOnlyList<PulloutLinkLineDto>>
{
    public async Task<IReadOnlyList<PulloutLinkLineDto>> Handle(GetPulloutLinksQuery request, CancellationToken cancellationToken)
    {
        var order = await db.PulloutTransactions.AsNoTracking()
            .Where(t => t.Id == request.PulloutTransactionId)
            .Select(t => new { t.WarehouseId, t.IsRejected, t.ConfirmedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (order is null || order.IsRejected || order.ConfirmedAt != null)
        {
            return [];
        }

        var shortPullouts = await PendingDemand.ShortPulloutsAsync(db, cancellationToken);
        var mine = shortPullouts
            .SelectMany(kv => kv.Value.Where(p => p.Id == request.PulloutTransactionId).Select(p => new { kv.Key.MaterialId, p.ShortBoxes }))
            .ToList();
        if (mine.Count == 0)
        {
            return [];
        }

        var materialIds = mine.Select(m => m.MaterialId).ToList();
        var names = await db.Materials.AsNoTracking().Where(m => materialIds.Contains(m.Id))
            .Select(m => new { m.Id, m.MaterialNumber, m.Description }).ToDictionaryAsync(m => m.Id, cancellationToken);
        var trucks = await PendingDemand.TrucksAsync(db, materialIds, cancellationToken);
        return mine
            .Select(m => new PulloutLinkLineDto(names[m.MaterialId].MaterialNumber, names[m.MaterialId].Description, m.ShortBoxes,
                trucks.GetValueOrDefault((order.WarehouseId, m.MaterialId)) ?? []))
            .OrderBy(l => l.MaterialNumber)
            .ToList();
    }
}
