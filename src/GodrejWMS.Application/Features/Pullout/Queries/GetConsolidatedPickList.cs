using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout.Queries;

// Consolidated Pick-list: what is still to be picked across all uploaded pullouts, with how far the pickers have got. For information only:
// nothing here writes, picks are still submitted order by order on the Picker Pick-list.
// Totals are the planned boxes; "done" is the part of them whose pick has been submitted (a skipped pick counts as done: it is dealt with).
// Progress stays visible while anything is open, but whatever is 100% done leaves the list: an AOP code once all its picks are submitted,
// and inside an AOP code a material once all of its picks are. Percentages of an AOP code count its finished materials too.

/// <summary>One AOP Code with its boxes (all brands together) and how many of them are done.</summary>
public sealed record ConsolidatedPickGroupDto(
    int? AopDescriptionId, string AopCode, decimal TotalBoxes, decimal DoneBoxes, int PercentDone, int LocationCount, int VehicleCount);

/// <param name="HasMapping">The caller has brands mapped to them, so a "My List" exists for them.</param>
/// <param name="MineOnly">The list is limited to the caller's brands (whether asked for or the default).</param>
/// <param name="MyBrandCodes">The caller's brands, for showing what "My List" means.</param>
public sealed record ConsolidatedPickListDto(
    IReadOnlyList<ConsolidatedPickGroupDto> Groups, decimal TotalBoxes, decimal DoneBoxes, int PercentDone, int OrderCount,
    bool HasMapping, bool MineOnly, IReadOnlyList<string> MyBrandCodes);

public sealed record ConsolidatedPickReferenceDto(string ReferenceNumber, decimal Boxes, decimal DoneBoxes);

/// <summary>Where boxes of a card go. <paramref name="Kind"/> is "Vehicle", or - when the vehicle field was left empty - "Destination",
/// or "Reference" when the destination is empty too. <paramref name="Destinations"/> lists where a vehicle's boxes go (empty for the
/// other kinds, whose name already says it).</summary>
public sealed record ConsolidatedPickVehicleDto(
    string Name, string Kind, decimal Boxes, decimal DoneBoxes, IReadOnlyList<ConsolidatedPickReferenceDto> References, IReadOnlyList<string> Destinations);

/// <summary>One material + PKM at one location, added up over every pullout that takes it from there. <paramref name="Boxes"/> is the planned
/// total, <paramref name="DoneBoxes"/> the part already submitted; <paramref name="OnVehicleBoxes"/> counts only boxes not yet picked.</summary>
public sealed record ConsolidatedPickCardDto(
    string Key,
    long MaterialNumber,
    string MaterialDescription,
    string MfgMonthLabel,
    string LocationCode,
    bool IsVirtual,
    string? WarehouseCode,
    decimal Boxes,
    decimal DoneBoxes,
    decimal OnVehicleBoxes,
    IReadOnlyList<ConsolidatedPickVehicleDto> Vehicles);

/// <summary>One rack code (the location-code prefix, e.g. "H1") with what is still to be picked in it, for a forklift driver working rack by rack.</summary>
/// <param name="FromLocation">First and last location of the whole rack (not only of what is open), e.g. "A-01-01" to "A-10-05".</param>
public sealed record ConsolidatedRackGroupDto(
    string RackCode, decimal TotalBoxes, decimal DoneBoxes, int PercentDone, int LocationCount, int VehicleCount,
    string? FromLocation = null, string? ToLocation = null);

public sealed record ConsolidatedRackListDto(
    IReadOnlyList<ConsolidatedRackGroupDto> Racks, decimal TotalBoxes, decimal DoneBoxes, int PercentDone, int OrderCount,
    bool HasMapping, bool MineOnly, IReadOnlyList<string> MyBrandCodes);

public sealed record ConsolidatedPickCardsDto(
    string AopCode, decimal TotalBoxes, decimal DoneBoxes, int PercentDone, IReadOnlyList<ConsolidatedPickCardDto> Cards);

/// <param name="MineOnly">True: only the caller's brands. False: everything. Null: "My List" when the caller has brands mapped, else everything.</param>
public sealed record GetConsolidatedPickListQuery(bool? MineOnly = null) : IRequest<ConsolidatedPickListDto>;

/// <param name="AopDescriptionId">Null for materials without an AOP description.</param>
/// <param name="MineOnly">As on <see cref="GetConsolidatedPickListQuery"/>: the screen passes on the scope it is showing.</param>
/// <param name="RackCode">When given, the cards are the open locations of that rack in walking order (column, then level) and the AOP code is ignored.</param>
public sealed record GetConsolidatedPickCardsQuery(int? AopDescriptionId, bool? MineOnly = null, string? RackCode = null) : IRequest<ConsolidatedPickCardsDto>;

/// <summary>The same open picks as <see cref="GetConsolidatedPickListQuery"/>, grouped by rack instead of AOP code.</summary>
public sealed record GetConsolidatedRackListQuery(bool? MineOnly = null) : IRequest<ConsolidatedRackListDto>;

public sealed class GetConsolidatedRackListHandler(IApplicationDbContext db, IPermissionService permissions, ICurrentUserService currentUser)
    : IRequestHandler<GetConsolidatedRackListQuery, ConsolidatedRackListDto>
{
    public async Task<ConsolidatedRackListDto> Handle(GetConsolidatedRackListQuery request, CancellationToken cancellationToken)
    {
        await ConsolidatedPicks.EnsureAllowedAsync(permissions, cancellationToken);
        var scope = await ConsolidatedPicks.ScopeAsync(db, currentUser, request.MineOnly, cancellationToken);
        var all = await ConsolidatedPicks.LoadAsync(db, null, scope.BrandIds, cancellationToken);

        // A rack with nothing left to pick has finished and leaves the list (the header totals still count it, see below).
        var picks = all.GroupBy(p => p.RackCode.ToUpperInvariant()).Where(g => g.Any(p => !p.Done)).SelectMany(g => g).ToList();

        var racks = picks
            .GroupBy(p => p.RackCode.ToUpperInvariant())
            .Select(g => new ConsolidatedRackGroupDto(
                g.First().RackCode,
                g.Sum(p => p.Boxes),
                g.Where(p => p.Done).Sum(p => p.Boxes),
                ConsolidatedPicks.Percent(g.Where(p => p.Done).Sum(p => p.Boxes), g.Sum(p => p.Boxes)),
                g.Select(p => p.PalletPositionId).Distinct().Count(),
                g.Select(ConsolidatedPicks.DeliveryKey).Distinct().Count()))
            .OrderBy(r => r.RackCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // The range a rack covers: its first and last location in walking order.
        var codes = racks.Select(r => r.RackCode.ToUpper()).ToList();
        var warehouseIds = picks.Select(p => p.WarehouseId).Distinct().ToList();
        var positions = await db.PalletPositions.AsNoTracking()
            .Where(p => !p.IsVirtual && p.IsActive && warehouseIds.Contains(p.Rack.WarehouseId) && codes.Contains(p.Rack.Code.ToUpper()))
            .Select(p => new { RackCode = p.Rack.Code, p.Column, p.Level, p.LocationCode })
            .ToListAsync(cancellationToken);
        var ranges = positions.GroupBy(p => p.RackCode.ToUpperInvariant()).ToDictionary(
            g => g.Key,
            g => (From: g.OrderBy(p => p.Column).ThenBy(p => p.Level).First().LocationCode, To: g.OrderBy(p => p.Column).ThenBy(p => p.Level).Last().LocationCode));
        racks = racks.Select(r => ranges.TryGetValue(r.RackCode.ToUpperInvariant(), out var range) ? r with { FromLocation = range.From, ToLocation = range.To } : r).ToList();

        // Header totals over every pick, finished racks included, so they match the By AOP code view.
        var total = all.Sum(p => p.Boxes);
        var done = all.Where(p => p.Done).Sum(p => p.Boxes);
        return new ConsolidatedRackListDto(racks, total, done, ConsolidatedPicks.Percent(done, total), all.Select(p => p.PulloutId).Distinct().Count(),
            scope.HasMapping, scope.MineOnly, scope.BrandCodes);
    }
}

public sealed class GetConsolidatedPickListHandler(IApplicationDbContext db, IPermissionService permissions, ICurrentUserService currentUser)
    : IRequestHandler<GetConsolidatedPickListQuery, ConsolidatedPickListDto>
{
    public async Task<ConsolidatedPickListDto> Handle(GetConsolidatedPickListQuery request, CancellationToken cancellationToken)
    {
        await ConsolidatedPicks.EnsureAllowedAsync(permissions, cancellationToken);
        var scope = await ConsolidatedPicks.ScopeAsync(db, currentUser, request.MineOnly, cancellationToken);
        var all = await ConsolidatedPicks.LoadAsync(db, null, scope.BrandIds, cancellationToken);

        // An AOP code with nothing left to pick has finished and leaves the list (the header totals still count it, see below).
        var picks = all.GroupBy(p => p.AopDescriptionId).Where(g => g.Any(p => !p.Done)).SelectMany(g => g).ToList();

        var groups = picks
            .GroupBy(p => p.AopDescriptionId)
            .Select(g => new ConsolidatedPickGroupDto(
                g.Key,
                ConsolidatedPicks.AopLabel(g.First().AopCode),
                g.Sum(p => p.Boxes),
                g.Where(p => p.Done).Sum(p => p.Boxes),
                ConsolidatedPicks.Percent(g.Where(p => p.Done).Sum(p => p.Boxes), g.Sum(p => p.Boxes)),
                g.Select(p => p.PalletPositionId).Distinct().Count(),
                g.Select(ConsolidatedPicks.DeliveryKey).Distinct().Count()))
            .OrderBy(g => g.AopCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Header totals over every pick, finished AOP codes included, so they match the By Rack view.
        var total = all.Sum(p => p.Boxes);
        var done = all.Where(p => p.Done).Sum(p => p.Boxes);
        return new ConsolidatedPickListDto(groups, total, done, ConsolidatedPicks.Percent(done, total), all.Select(p => p.PulloutId).Distinct().Count(),
            scope.HasMapping, scope.MineOnly, scope.BrandCodes);
    }
}

public sealed class GetConsolidatedPickCardsHandler(IApplicationDbContext db, IPermissionService permissions, ICurrentUserService currentUser)
    : IRequestHandler<GetConsolidatedPickCardsQuery, ConsolidatedPickCardsDto>
{
    public async Task<ConsolidatedPickCardsDto> Handle(GetConsolidatedPickCardsQuery request, CancellationToken cancellationToken)
    {
        await ConsolidatedPicks.EnsureAllowedAsync(permissions, cancellationToken);
        var scope = await ConsolidatedPicks.ScopeAsync(db, currentUser, request.MineOnly, cancellationToken);
        var picks = await ConsolidatedPicks.LoadAsync(db, request, scope.BrandIds, cancellationToken);
        if (picks.Count == 0)
        {
            // The supervisor confirmed every pick-list of this group meanwhile.
            return new ConsolidatedPickCardsDto(string.Empty, 0m, 0m, 0, []);
        }

        // The figures of the AOP code (or rack) count everything in it; the cards are only the materials that still have something to pick.
        var aopTotal = picks.Sum(p => p.Boxes);
        var aopDone = picks.Where(p => p.Done).Sum(p => p.Boxes);
        var byRack = !string.IsNullOrWhiteSpace(request.RackCode);
        var openMaterials = picks.Where(p => !p.Done).Select(p => p.MaterialId).ToHashSet();
        var aopCode = byRack ? picks[0].RackCode : ConsolidatedPicks.AopLabel(picks[0].AopCode);
        // By rack, a card is a location + material + PKM: only those with something left to pick (done ones are not walked to).
        picks = byRack
            ? picks.GroupBy(p => (p.WarehouseId, p.MaterialId, p.MfgMonth, p.PalletPositionId)).Where(g => g.Any(p => !p.Done)).SelectMany(g => g).ToList()
            : picks.Where(p => openMaterials.Contains(p.MaterialId)).ToList();
        if (picks.Count == 0)
        {
            return new ConsolidatedPickCardsDto(aopCode, aopTotal, aopDone, ConsolidatedPicks.Percent(aopDone, aopTotal), []);
        }

        var onVehicle = await ConsolidatedPicks.OnVehicleAsync(db, picks, cancellationToken);

        // The warehouse is named only when the list spans more than one (location codes repeat between warehouses).
        var warehouseIds = picks.Select(p => p.WarehouseId).Distinct().ToList();
        var warehouses = warehouseIds.Count < 2
            ? new Dictionary<int, string>()
            : await db.Warehouses.AsNoTracking()
                .Where(w => warehouseIds.Contains(w.Id))
                .ToDictionaryAsync(w => w.Id, w => w.Code, cancellationToken);

        var walking = picks.GroupBy(p => p.LocationCode).ToDictionary(g => g.Key, g => (g.First().Column, g.First().Level));
        var cards = picks
            .GroupBy(p => (p.WarehouseId, p.MaterialId, p.MfgMonth, p.PalletPositionId))
            .Select(g =>
            {
                var first = g.First();
                var vehicles = g
                    .GroupBy(ConsolidatedPicks.DeliveryKey)
                    .Select(v => new ConsolidatedPickVehicleDto(
                        ConsolidatedPicks.Delivery(v.First()).Name,
                        v.Key.Kind,
                        v.Sum(p => p.Boxes),
                        v.Where(p => p.Done).Sum(p => p.Boxes),
                        v.GroupBy(p => p.ReferenceNumber)
                            .Select(r => new ConsolidatedPickReferenceDto(r.Key, r.Sum(p => p.Boxes), r.Where(p => p.Done).Sum(p => p.Boxes)))
                            .OrderBy(r => r.ReferenceNumber, StringComparer.Ordinal)
                            .ToList(),
                        v.Key.Kind != ConsolidatedPicks.Vehicle ? [] : v
                            .Where(p => !string.IsNullOrWhiteSpace(p.PlantName))
                            .Select(p => p.PlantName!.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                            .ToList()))
                    .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                return new ConsolidatedPickCardDto(
                    $"{g.Key.WarehouseId}-{g.Key.MaterialId}-{g.Key.MfgMonth}-{g.Key.PalletPositionId}",
                    first.MaterialNumber,
                    first.MaterialDescription,
                    MfgMonthParser.Format(g.Key.MfgMonth),
                    first.LocationCode,
                    first.IsVirtual,
                    warehouses.GetValueOrDefault(g.Key.WarehouseId),
                    g.Sum(p => p.Boxes),
                    g.Where(p => p.Done).Sum(p => p.Boxes),
                    onVehicle.GetValueOrDefault(g.Key),
                    vehicles);
            })
            .ToList();
        cards = (byRack
                // Along the rack: column by column, bottom level first within a column.
                ? cards.OrderBy(c => c.WarehouseCode, StringComparer.OrdinalIgnoreCase).ThenBy(c => walking.GetValueOrDefault(c.LocationCode).Column)
                    .ThenBy(c => walking.GetValueOrDefault(c.LocationCode).Level).ThenBy(c => c.LocationCode, StringComparer.OrdinalIgnoreCase)
                : cards.OrderBy(c => c.WarehouseCode, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.LocationCode, StringComparer.OrdinalIgnoreCase))
            .ThenBy(c => c.MaterialNumber)
            .ThenBy(c => c.MfgMonthLabel, StringComparer.Ordinal)
            .ToList();

        return new ConsolidatedPickCardsDto(aopCode, aopTotal, aopDone, ConsolidatedPicks.Percent(aopDone, aopTotal), cards);
    }
}

internal static class ConsolidatedPicks
{
    public const string Vehicle = "Vehicle";
    public const string Destination = "Destination";
    public const string Reference = "Reference";

    internal sealed record OpenPick(
        int PulloutId, int WarehouseId, string ReferenceNumber, bool IsPosted, string? VehicleNumber, string? PlantName,
        int MaterialId, long MaterialNumber, string MaterialDescription,
        int? AopDescriptionId, string? AopCode,
        int MfgMonth, int PalletPositionId, string LocationCode, bool IsVirtual, decimal Boxes, bool Done,
        string RackCode = "", int Column = 0, int Level = 0);

    /// <summary>Whole per cent, rounded down so that 100 is shown only when everything is done.</summary>
    public static int Percent(decimal done, decimal total) =>
        total <= 0 ? 0 : (int)Math.Min(100m, Math.Floor(done * 100m / total));

    public static async Task EnsureAllowedAsync(IPermissionService permissions, CancellationToken cancellationToken)
    {
        if (!await permissions.HasPermissionAsync(PermissionKeys.Pullout.Pick, cancellationToken)
            && !await permissions.HasPermissionAsync(PermissionKeys.Pullout.Confirm, cancellationToken))
        {
            throw new UnauthorizedAccessException("You do not have permission to view the consolidated pick-list.");
        }
    }

    public static string AopLabel(string? code) => string.IsNullOrWhiteSpace(code) ? "No AOP" : code;

    public static (string Name, string Kind) Delivery(OpenPick pick) =>
        !string.IsNullOrWhiteSpace(pick.VehicleNumber) ? (pick.VehicleNumber.Trim(), Vehicle)
        : !string.IsNullOrWhiteSpace(pick.PlantName) ? (pick.PlantName.Trim(), Destination)
        : (pick.ReferenceNumber, Reference);

    /// <summary>The same vehicle typed in different letter case on two sheets counts once.</summary>
    public static (string Name, string Kind) DeliveryKey(OpenPick pick)
    {
        var (name, kind) = Delivery(pick);
        return (name.ToUpperInvariant(), kind);
    }

    /// <summary>Every pick, submitted or not, of the pullouts the Picker Pick-list works on (<see cref="GetPickerPendingPulloutsQuery"/>):
    /// posted and not confirmed, plus older saved drafts that already have picks. The callers drop what is completely done.</summary>
    /// <summary>What the caller is looking at: <see cref="BrandIds"/> is null for the whole list, otherwise the brands of "My List".</summary>
    internal sealed record Scope(bool HasMapping, bool MineOnly, IReadOnlyCollection<int>? BrandIds, IReadOnlyList<string> BrandCodes);

    public static async Task<Scope> ScopeAsync(
        IApplicationDbContext db, ICurrentUserService currentUser, bool? mineOnly, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        var mine = userId is null
            ? []
            : await db.BrandPickerAssignments.AsNoTracking().Where(a => a.UserId == userId)
                .Select(a => new { a.BrandId, a.Brand.Code }).ToListAsync(cancellationToken);
        var hasMapping = mine.Count > 0;
        var narrow = mineOnly ?? hasMapping;
        return new Scope(hasMapping, narrow,
            narrow ? mine.Select(m => m.BrandId).ToList() : null,
            mine.Select(m => m.Code).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public static async Task<List<OpenPick>> LoadAsync(
        IApplicationDbContext db, GetConsolidatedPickCardsQuery? group, IReadOnlyCollection<int>? brandIds, CancellationToken cancellationToken)
    {
        // The user's warehouse access applies through the query filter on picks.
        var rows = db.PulloutPicks.AsNoTracking()
            .Where(p => p.QuantityBoxes > 0
                && !p.PulloutTransactionLine.PulloutTransaction.IsRejected
                && ((p.PulloutTransactionLine.PulloutTransaction.IsConfirmed
                        && p.PulloutTransactionLine.PulloutTransaction.UploadHash != null
                        && p.PulloutTransactionLine.PulloutTransaction.ConfirmedAt == null)
                    || !p.PulloutTransactionLine.PulloutTransaction.IsConfirmed));

        if (brandIds is not null)
        {
            // "My List": only materials of the caller's brands (an empty set shows nothing).
            rows = rows.Where(p => p.PulloutTransactionLine.Material.BrandId != null
                && brandIds.Contains(p.PulloutTransactionLine.Material.BrandId.Value));
        }

        if (group is not null && !string.IsNullOrWhiteSpace(group.RackCode))
        {
            var rack = group.RackCode.Trim().ToUpper();
            rows = rows.Where(p => p.PalletPosition.Rack.Code.ToUpper() == rack);
        }
        else if (group is not null)
        {
            var aopId = group.AopDescriptionId;
            rows = rows.Where(p => p.PulloutTransactionLine.Material.AopDescriptionId == aopId);
        }

        var picks = await rows
            .Select(p => new OpenPick(
                p.PulloutTransactionLine.PulloutTransactionId,
                p.PulloutTransactionLine.PulloutTransaction.WarehouseId,
                p.PulloutTransactionLine.PulloutTransaction.ReferenceNumber,
                p.PulloutTransactionLine.PulloutTransaction.IsConfirmed,
                p.PulloutTransactionLine.PulloutTransaction.VehicleNumber,
                p.PulloutTransactionLine.PlantName,
                p.PulloutTransactionLine.MaterialId,
                p.PulloutTransactionLine.Material.MaterialNumber,
                p.PulloutTransactionLine.Material.Description,
                p.PulloutTransactionLine.Material.AopDescriptionId,
                p.PulloutTransactionLine.Material.AopDescription != null ? p.PulloutTransactionLine.Material.AopDescription.Code : null,
                p.MfgMonth,
                p.PalletPositionId,
                p.PalletPosition.LocationCode,
                p.PalletPosition.IsVirtual,
                p.QuantityBoxes,
                p.PickedAt != null,
                p.PalletPosition.Rack.Code,
                p.PalletPosition.Column,
                p.PalletPosition.Level))
            .ToListAsync(cancellationToken);

        return await FillDestinationAsync(db, picks, cancellationToken);
    }

    /// <summary>A line without a destination takes the first one entered on its pullout, as the pick-list queue shows it.</summary>
    private static async Task<List<OpenPick>> FillDestinationAsync(
        IApplicationDbContext db, List<OpenPick> picks, CancellationToken cancellationToken)
    {
        var missing = picks
            .Where(p => string.IsNullOrWhiteSpace(p.PlantName))
            .Select(p => p.PulloutId).Distinct().ToList();
        if (missing.Count == 0)
        {
            return picks;
        }

        var names = (await db.PulloutTransactionLines.AsNoTracking()
                .Where(l => missing.Contains(l.PulloutTransactionId) && l.PlantName != null && l.PlantName != "")
                .Select(l => new { l.PulloutTransactionId, l.Id, l.PlantName })
                .ToListAsync(cancellationToken))
            .GroupBy(l => l.PulloutTransactionId)
            .ToDictionary(g => g.Key, g => g.OrderBy(l => l.Id).First().PlantName);

        return picks
            .Select(p => string.IsNullOrWhiteSpace(p.PlantName) && names.TryGetValue(p.PulloutId, out var name)
                ? p with { PlantName = name }
                : p)
            .ToList();
    }

    /// <summary>Boxes per card that may still be on the inward vehicle: inward put-aways reserved for the pullout that takes them
    /// (the same source as the note on the Picker Pick-list).</summary>
    public static async Task<Dictionary<(int WarehouseId, int MaterialId, int MfgMonth, int PalletPositionId), decimal>> OnVehicleAsync(
        IApplicationDbContext db, IReadOnlyList<OpenPick> picks, CancellationToken cancellationToken)
    {
        var posted = picks.Where(p => p.IsPosted).ToList();
        if (posted.All(p => p.Done))
        {
            return new Dictionary<(int, int, int, int), decimal>();
        }
        var result = new Dictionary<(int, int, int, int), decimal>();
        if (posted.Count == 0)
        {
            return result;
        }

        var reasons = posted.Select(p => PutawayPickReservation.ReasonFor(p.ReferenceNumber)).Distinct().ToList();
        var positionIds = posted.Select(p => p.PalletPositionId).Distinct().ToList();
        var reserved = (await db.InwardPutaways.AsNoTracking()
                .Where(p => p.ExcludedLocation == PutawayPickReservation.Label && p.OverrideReason != null && reasons.Contains(p.OverrideReason)
                    && positionIds.Contains(p.PalletPositionId)
                    && !p.InwardTransactionLine.InwardTransaction.IsRejected && p.InwardTransactionLine.MfgMonth != null)
                .Select(p => new
                {
                    p.OverrideReason,
                    p.InwardTransactionLine.MaterialId,
                    Mfg = p.InwardTransactionLine.MfgMonth!.Value,
                    p.PalletPositionId,
                    p.QuantityBoxes
                })
                .ToListAsync(cancellationToken))
            .GroupBy(r => (Reason: r.OverrideReason!, r.MaterialId, r.Mfg, r.PalletPositionId))
            .ToDictionary(g => g.Key, g => g.Sum(r => r.QuantityBoxes));

        foreach (var order in posted.GroupBy(p => (p.WarehouseId, p.ReferenceNumber, p.MaterialId, p.MfgMonth, p.PalletPositionId)))
        {
            var key = order.Key;
            if (!reserved.TryGetValue(
                    (PutawayPickReservation.ReasonFor(key.ReferenceNumber), key.MaterialId, key.MfgMonth, key.PalletPositionId), out var boxes))
            {
                continue;
            }

            // The reservation is handed to the order's picks in order, so boxes the picker already confirmed at this cell
            // have used it up first; only what is left can still be on the vehicle for the picks that remain.
            var openBoxes = order.Where(p => !p.Done).Sum(p => p.Boxes);
            var left = Math.Max(0m, boxes - order.Where(p => p.Done).Sum(p => p.Boxes));
            var card = (key.WarehouseId, key.MaterialId, key.MfgMonth, key.PalletPositionId);
            result[card] = result.GetValueOrDefault(card) + Math.Min(left, openBoxes);
        }

        return result;
    }
}
