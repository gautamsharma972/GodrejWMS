using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout.Queries;

// Consolidated Pick-list: everything still to be picked across all uploaded pullouts, for information only.
// Nothing here writes; picks are still submitted order by order on the Picker Pick-list.

/// <summary>One Brand Code + AOP Code with the boxes still to be picked under it.</summary>
public sealed record ConsolidatedPickGroupDto(
    int? BrandId, string BrandCode, int? AopDescriptionId, string AopCode, decimal TotalBoxes, int LocationCount, int VehicleCount);

public sealed record ConsolidatedPickListDto(
    IReadOnlyList<ConsolidatedPickGroupDto> Groups, decimal TotalBoxes, int OrderCount);

public sealed record ConsolidatedPickReferenceDto(string ReferenceNumber, decimal Boxes);

/// <summary>Where boxes of a card go. <paramref name="Kind"/> is "Vehicle", or - when the vehicle field was left empty - "Destination",
/// or "Reference" when the destination is empty too.</summary>
public sealed record ConsolidatedPickVehicleDto(
    string Name, string Kind, decimal Boxes, IReadOnlyList<ConsolidatedPickReferenceDto> References);

/// <summary>One material + PKM at one location, added up over every pullout that still has to take it from there.</summary>
public sealed record ConsolidatedPickCardDto(
    string Key,
    long MaterialNumber,
    string MaterialDescription,
    string MfgMonthLabel,
    string LocationCode,
    bool IsVirtual,
    string? WarehouseCode,
    decimal Boxes,
    decimal OnVehicleBoxes,
    IReadOnlyList<ConsolidatedPickVehicleDto> Vehicles);

public sealed record ConsolidatedPickCardsDto(
    string BrandCode, string AopCode, decimal TotalBoxes, IReadOnlyList<ConsolidatedPickCardDto> Cards);

public sealed record GetConsolidatedPickListQuery : IRequest<ConsolidatedPickListDto>;

/// <param name="BrandId">Null for materials without a brand.</param>
/// <param name="AopDescriptionId">Null for materials without an AOP description.</param>
public sealed record GetConsolidatedPickCardsQuery(int? BrandId, int? AopDescriptionId) : IRequest<ConsolidatedPickCardsDto>;

public sealed class GetConsolidatedPickListHandler(IApplicationDbContext db, IPermissionService permissions)
    : IRequestHandler<GetConsolidatedPickListQuery, ConsolidatedPickListDto>
{
    public async Task<ConsolidatedPickListDto> Handle(GetConsolidatedPickListQuery request, CancellationToken cancellationToken)
    {
        await ConsolidatedPicks.EnsureAllowedAsync(permissions, cancellationToken);
        var picks = await ConsolidatedPicks.LoadAsync(db, null, cancellationToken);

        var groups = picks
            .GroupBy(p => (p.BrandId, p.AopDescriptionId))
            .Select(g => new ConsolidatedPickGroupDto(
                g.Key.BrandId,
                ConsolidatedPicks.BrandLabel(g.First().BrandCode),
                g.Key.AopDescriptionId,
                ConsolidatedPicks.AopLabel(g.First().AopCode),
                g.Sum(p => p.Boxes),
                g.Select(p => p.PalletPositionId).Distinct().Count(),
                g.Select(ConsolidatedPicks.DeliveryKey).Distinct().Count()))
            .OrderBy(g => g.BrandCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.AopCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ConsolidatedPickListDto(groups, picks.Sum(p => p.Boxes), picks.Select(p => p.PulloutId).Distinct().Count());
    }
}

public sealed class GetConsolidatedPickCardsHandler(IApplicationDbContext db, IPermissionService permissions)
    : IRequestHandler<GetConsolidatedPickCardsQuery, ConsolidatedPickCardsDto>
{
    public async Task<ConsolidatedPickCardsDto> Handle(GetConsolidatedPickCardsQuery request, CancellationToken cancellationToken)
    {
        await ConsolidatedPicks.EnsureAllowedAsync(permissions, cancellationToken);
        var picks = await ConsolidatedPicks.LoadAsync(db, request, cancellationToken);
        if (picks.Count == 0)
        {
            // Everything under this group has been submitted meanwhile.
            return new ConsolidatedPickCardsDto(string.Empty, string.Empty, 0m, []);
        }

        var onVehicle = await ConsolidatedPicks.OnVehicleAsync(db, picks, cancellationToken);

        // The warehouse is named only when the list spans more than one (location codes repeat between warehouses).
        var warehouseIds = picks.Select(p => p.WarehouseId).Distinct().ToList();
        var warehouses = warehouseIds.Count < 2
            ? new Dictionary<int, string>()
            : await db.Warehouses.AsNoTracking()
                .Where(w => warehouseIds.Contains(w.Id))
                .ToDictionaryAsync(w => w.Id, w => w.Code, cancellationToken);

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
                        v.GroupBy(p => p.ReferenceNumber)
                            .Select(r => new ConsolidatedPickReferenceDto(r.Key, r.Sum(p => p.Boxes)))
                            .OrderBy(r => r.ReferenceNumber, StringComparer.Ordinal)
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
                    onVehicle.GetValueOrDefault(g.Key),
                    vehicles);
            })
            .OrderBy(c => c.WarehouseCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.LocationCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.MaterialNumber)
            .ThenBy(c => c.MfgMonthLabel, StringComparer.Ordinal)
            .ToList();

        return new ConsolidatedPickCardsDto(
            ConsolidatedPicks.BrandLabel(picks[0].BrandCode), ConsolidatedPicks.AopLabel(picks[0].AopCode), picks.Sum(p => p.Boxes), cards);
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
        int? BrandId, string? BrandCode, int? AopDescriptionId, string? AopCode,
        int MfgMonth, int PalletPositionId, string LocationCode, bool IsVirtual, decimal Boxes);

    public static async Task EnsureAllowedAsync(IPermissionService permissions, CancellationToken cancellationToken)
    {
        if (!await permissions.HasPermissionAsync(PermissionKeys.Pullout.Pick, cancellationToken)
            && !await permissions.HasPermissionAsync(PermissionKeys.Pullout.Confirm, cancellationToken))
        {
            throw new UnauthorizedAccessException("You do not have permission to view the consolidated pick-list.");
        }
    }

    public static string BrandLabel(string? code) => string.IsNullOrWhiteSpace(code) ? "No brand" : code;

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

    /// <summary>Picks not yet submitted, of the same pullouts the Picker Pick-list works on
    /// (<see cref="GetPickerPendingPulloutsQuery"/>): posted and not confirmed, plus older saved drafts that already have picks.</summary>
    public static async Task<List<OpenPick>> LoadAsync(
        IApplicationDbContext db, GetConsolidatedPickCardsQuery? group, CancellationToken cancellationToken)
    {
        // The user's warehouse access applies through the query filter on picks.
        var rows = db.PulloutPicks.AsNoTracking()
            .Where(p => p.PickedAt == null && p.QuantityBoxes > 0
                && !p.PulloutTransactionLine.PulloutTransaction.IsRejected
                && ((p.PulloutTransactionLine.PulloutTransaction.IsConfirmed
                        && p.PulloutTransactionLine.PulloutTransaction.UploadHash != null
                        && p.PulloutTransactionLine.PulloutTransaction.ConfirmedAt == null)
                    || !p.PulloutTransactionLine.PulloutTransaction.IsConfirmed));

        if (group is not null)
        {
            var brandId = group.BrandId;
            var aopId = group.AopDescriptionId;
            rows = rows.Where(p => p.PulloutTransactionLine.Material.BrandId == brandId
                && p.PulloutTransactionLine.Material.AopDescriptionId == aopId);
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
                p.PulloutTransactionLine.Material.BrandId,
                p.PulloutTransactionLine.Material.Brand != null ? p.PulloutTransactionLine.Material.Brand.Code : null,
                p.PulloutTransactionLine.Material.AopDescriptionId,
                p.PulloutTransactionLine.Material.AopDescription != null ? p.PulloutTransactionLine.Material.AopDescription.Code : null,
                p.MfgMonth,
                p.PalletPositionId,
                p.PalletPosition.LocationCode,
                p.PalletPosition.IsVirtual,
                p.QuantityBoxes))
            .ToListAsync(cancellationToken);

        return await FillDestinationAsync(db, picks, cancellationToken);
    }

    /// <summary>A line without a destination takes the first one entered on its pullout, as the pick-list queue shows it.</summary>
    private static async Task<List<OpenPick>> FillDestinationAsync(
        IApplicationDbContext db, List<OpenPick> picks, CancellationToken cancellationToken)
    {
        var missing = picks
            .Where(p => string.IsNullOrWhiteSpace(p.VehicleNumber) && string.IsNullOrWhiteSpace(p.PlantName))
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

            var card = (key.WarehouseId, key.MaterialId, key.MfgMonth, key.PalletPositionId);
            result[card] = result.GetValueOrDefault(card) + Math.Min(boxes, order.Sum(p => p.Boxes));
        }

        return result;
    }
}
