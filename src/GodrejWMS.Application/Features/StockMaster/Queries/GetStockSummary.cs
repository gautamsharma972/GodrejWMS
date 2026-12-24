using GodrejWMS.Application.Common;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Inward;
using GodrejWMS.Application.Features.StockMaster.Dtos;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GodrejWMS.Application.Features.StockMaster.Queries;

/// <summary>Dashboard KPIs: capacity utilization, active materials, and live operation signals.</summary>
public sealed record GetStockSummaryQuery : IRequest<StockSummaryDto>;

/// <summary>Bound from the "Capacity" config section.</summary>
public sealed class StockCapacityOptions
{
    /// <summary>Boxes assumed for one pallet of an empty location (no stock, no pending put-away), whose material
    /// - and so its real pallet size - is not known yet.</summary>
    public int DefaultPalletCapacityBoxes { get; set; } = 40;
}

public sealed class GetStockSummaryHandler(IApplicationDbContext db, IOptions<StockCapacityOptions>? capacityOptions = null)
    : IRequestHandler<GetStockSummaryQuery, StockSummaryDto>
{
    public async Task<StockSummaryDto> Handle(GetStockSummaryQuery request, CancellationToken cancellationToken)
    {
        var today = new DateTimeOffset(DateTime.Today);
        var tomorrow = today.AddDays(1);

        // Physical figures: the hidden overflow rack and the virtual locations are reported separately below.
        var totalRacks = await db.Racks.CountAsync(r => r.IsActive && !r.IsSystem, cancellationToken);
        var totalPositions = await db.PalletPositions.CountAsync(p => p.IsActive && !p.IsVirtual, cancellationToken);

        // Capacity of a position is driven by whichever material occupies (or is reserved against, via
        // a pending put-away) it - a position only ever holds one material at a time. A position with
        // neither has no material context, so it is counted at the default pallet size instead
        // (MaxPallets x DefaultPalletCapacityBoxes) - otherwise empty racks would look like zero room.
        var positionCapacities = await db.PalletPositions
            .Where(p => p.IsActive && !p.IsVirtual)
            .Select(p => new
            {
                p.Id,
                p.MaxPallets,
                Occupied = p.StockBatches.Where(b => b.Material.IsActive).Sum(b => (decimal?)b.QuantityBoxes) ?? 0m,
                Reserved = db.InwardPutaways.Where(r => !r.IsConfirmed && r.PalletPositionId == p.Id).Sum(r => (decimal?)r.QuantityBoxes) ?? 0m,
                PalletCapacityBoxes = p.StockBatches.Where(b => b.Material.IsActive).Where(b => b.QuantityBoxes > 0).Min(b => (int?)b.Material.PalletCapacityBoxes)
                    ?? db.InwardPutaways.Where(r => !r.IsConfirmed && r.PalletPositionId == p.Id)
                        .Select(r => (int?)r.InwardTransactionLine.Material.PalletCapacityBoxes).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        var defaultPalletCapacity = Math.Max(0, capacityOptions?.Value.DefaultPalletCapacityBoxes ?? new StockCapacityOptions().DefaultPalletCapacityBoxes);
        var emptyLocations = positionCapacities.Where(p => p.PalletCapacityBoxes is null).ToList();
        var emptyCapacityBoxes = emptyLocations.Sum(p => p.MaxPallets * defaultPalletCapacity);
        var totalCapacityBoxes = (int)positionCapacities.Sum(p => p.MaxPallets * (p.PalletCapacityBoxes ?? 0)) + emptyCapacityBoxes;
        var fullLocationCount = positionCapacities.Count(p =>
            p.PalletCapacityBoxes is { } cap && p.Occupied + p.Reserved >= p.MaxPallets * cap);

        // Floor (mixed-material) locations count pallets per material, boxes waiting to be picked included (see LocationFill): their
        // capacity and "full" come from that instead of Max Pallets x the smallest pallet size.
        var floorFills = await LocationFill.FloorFillsAsync(db, null, cancellationToken);
        foreach (var p in positionCapacities.Where(p => floorFills.ContainsKey(p.Id)))
        {
            var floor = floorFills[p.Id];
            var rackCapacity = p.PalletCapacityBoxes is { } cap ? p.MaxPallets * cap : p.MaxPallets * defaultPalletCapacity;
            totalCapacityBoxes += (int)(floor.CapacityBoxes ?? p.MaxPallets * defaultPalletCapacity) - rackCapacity;
            var wasFull = p.PalletCapacityBoxes is { } c && p.Occupied + p.Reserved >= p.MaxPallets * c;
            fullLocationCount += (floor.IsFull ? 1 : 0) - (wasFull ? 1 : 0);
        }

        var occupiedPositions = await db.PalletPositions
            .Where(p => p.IsActive && !p.IsVirtual && p.StockBatches.Where(b => b.Material.IsActive).Sum(b => b.QuantityBoxes) > 0)
            .CountAsync(cancellationToken);

        var totalStockBoxes = await db.StockBatches.SumAsync(b => (decimal?)b.QuantityBoxes, cancellationToken) ?? 0m;
        var virtualStockBoxes = await db.StockBatches.Where(b => b.PalletPosition.IsVirtual)
            .SumAsync(b => (decimal?)b.QuantityBoxes, cancellationToken) ?? 0m;
        var virtualLocationsInUse = await db.PalletPositions
            .CountAsync(p => p.IsVirtual && p.VirtualStatus == VirtualLocationStatus.InUse, cancellationToken);
        // Reservations that never became stock (GRNs of the old workflow, posted only at confirm): they still take room on top of the stock.
        var unpostedReservedBoxes = await db.InwardPutaways
            .Where(p => !p.IsConfirmed)
            .SumAsync(p => (decimal?)p.QuantityBoxes, cancellationToken) ?? 0m;

        var totalActiveMaterials = await db.Materials.CountAsync(m => m.IsActive, cancellationToken);

        // Put-aways still waiting for the picker: the boxes are on the vehicle (posted to their location on upload, or an old-style reservation).
        // The same rule as the Pending Confirmation report and the Picker Put-away list.
        var label = PutawayPickReservation.Label;
        var waitingPutaways = db.InwardPutaways.Where(p => !p.InwardTransactionLine.InwardTransaction.IsRejected
            && !p.IsPickerPlaced && !p.IsExcludedLocked && p.ExcludedLocation == null && p.QuantityBoxes > 0
            && (p.InwardTransactionLine.InwardTransaction.PostedAt != null || !p.IsConfirmed));
        var pendingPutawayBoxes = await waitingPutaways.SumAsync(p => (decimal?)p.QuantityBoxes, cancellationToken) ?? 0m;
        var reservedLocationCount = await waitingPutaways.Select(p => p.PalletPositionId).Distinct().CountAsync(cancellationToken);
        var putawayQueueTransactions = await waitingPutaways.Select(p => p.InwardTransactionLine.InwardTransactionId).Distinct().CountAsync(cancellationToken);

        // GRNs awaiting confirmation: something still to put away, or everything submitted and waiting for the supervisor's Confirm.
        // Pending = uploaded and not initiated yet + initiated + partly done (the uploaded ones have no put-away yet).
        var pendingPutawayTransactions = await db.InwardTransactions
            .CountAsync(t => !t.IsRejected && (t.Status == GodrejWMS.Domain.Enums.OrderStatus.Draft || t.Lines.SelectMany(l => l.Putaways).Any(p =>
                (!p.IsPickerPlaced && !p.IsExcludedLocked && p.ExcludedLocation == null && (t.PostedAt != null || !p.IsConfirmed))
                || (p.IsPickerPlaced && !p.IsExcludedLocked && p.ExcludedLocation != label))), cancellationToken);

        // Pullouts posted on upload whose Loading Completed has not been pressed yet - the same pick-lists the Picker Pick-list screen shows.
        // One with no pick at all (nothing could be allocated) has nothing to pick or confirm, so it is not counted.
        var pendingPulloutTransactions = await db.PulloutTransactions
            .CountAsync(t => !t.IsRejected && (t.Status == GodrejWMS.Domain.Enums.OrderStatus.Draft
                || (t.IsConfirmed && t.ConfirmedAt == null && t.UploadHash != null && t.Lines.Any(l => l.Picks.Any()))), cancellationToken);

        // Exceptions of open work only, so the figure returns to zero once the work is dealt with: GRNs not confirmed yet (some location not
        // locked, or no location at all) and pullouts not loading-completed. Rejected ones are left out.
        var inwardExceptionLines = await db.InwardTransactionLines
            .CountAsync(l => l.Status != AllocationStatus.Fulfilled && l.Status != AllocationStatus.Pending && !l.InwardTransaction.IsRejected
                && (!l.InwardTransaction.Lines.SelectMany(x => x.Putaways).Any()
                    || l.InwardTransaction.Lines.SelectMany(x => x.Putaways).Any(p => !p.IsExcludedLocked)), cancellationToken);

        var pulloutExceptionLines = await db.PulloutTransactionLines
            .CountAsync(l => l.Status != AllocationStatus.Fulfilled && l.Status != AllocationStatus.Pending && !l.PulloutTransaction.IsRejected
                && l.PulloutTransaction.IsConfirmed && l.PulloutTransaction.ConfirmedAt == null, cancellationToken);

        var todayInwardTransactions = await db.InwardTransactions
            .CountAsync(t => !t.IsRejected && t.CreatedAt >= today && t.CreatedAt < tomorrow, cancellationToken);

        var todayInwardBoxes = await db.InwardTransactionLines
            .Where(l => !l.InwardTransaction.IsRejected)
            .Where(l => l.InwardTransaction.CreatedAt >= today && l.InwardTransaction.CreatedAt < tomorrow)
            .SumAsync(l => (decimal?)l.RequestedQuantityBoxes, cancellationToken) ?? 0m;

        // Boxes the pickers put away today (any GRN). The picker's submit stamps the location's time; the supervisor's Confirm does not.
        var todayConfirmedBoxes = await db.InwardPutaways
            .Where(p => p.IsPickerPlaced && !p.InwardTransactionLine.InwardTransaction.IsRejected
                && p.ConfirmedAt >= today && p.ConfirmedAt < tomorrow)
            .SumAsync(p => (decimal?)p.QuantityBoxes, cancellationToken) ?? 0m;

        var todayPulloutTransactions = await db.PulloutTransactions
            .CountAsync(t => !t.IsRejected && t.CreatedAt >= today && t.CreatedAt < tomorrow, cancellationToken);

        // Boxes the pickers picked today (any pullout): what they submitted, which can differ from the planned quantity.
        var todayPickedBoxes = await db.PulloutPicks
            .Where(p => !p.PulloutTransactionLine.PulloutTransaction.IsRejected && p.PickedAt >= today && p.PickedAt < tomorrow)
            .SumAsync(p => (decimal?)(p.PickedQuantityBoxes ?? p.QuantityBoxes), cancellationToken) ?? 0m;

        // Pullouts whose Loading Completed was pressed today.
        var todayLoadingCompleted = await db.PulloutTransactions
            .Where(t => !t.IsRejected && t.UploadHash != null && t.ConfirmedAt >= today && t.ConfirmedAt < tomorrow)
            .Select(t => new { Boxes = t.Lines.Sum(l => (decimal?)l.PickedQuantityBoxes) ?? 0m })
            .ToListAsync(cancellationToken);

        var todayPulloutBoxes = await db.PulloutTransactionLines
            .Where(l => l.PulloutTransaction.IsConfirmed && !l.PulloutTransaction.IsRejected)
            .Where(l => l.PulloutTransaction.CreatedAt >= today && l.PulloutTransaction.CreatedAt < tomorrow)
            .SumAsync(l => (decimal?)l.PickedQuantityBoxes, cancellationToken) ?? 0m;

        // Overflow stock sits outside the physical capacity, so it must not eat into the physical free capacity either.
        // Boxes waiting for put-away on a GRN posted on upload are already in the stock figure, so only unposted reservations are added.
        var freeCapacityBoxes = Math.Max(0, totalCapacityBoxes - (totalStockBoxes - virtualStockBoxes) - unpostedReservedBoxes);

        var lowStockLocationCount = await db.StockBatches
            .Where(b => b.QuantityBoxes > 0
                && b.Material.PalletCapacityBoxes > 0
                && b.QuantityBoxes <= b.Material.PalletCapacityBoxes * 0.10m)
            .Select(b => b.PalletPositionId)
            .Distinct()
            .CountAsync(cancellationToken);

        return new StockSummaryDto(
            totalRacks,
            totalPositions,
            occupiedPositions,
            totalPositions == 0 ? 0 : Math.Round(100m * occupiedPositions / totalPositions, 1),
            totalCapacityBoxes,
            totalStockBoxes,
            totalActiveMaterials,
            pendingPutawayTransactions,
            pendingPulloutTransactions,
            pendingPutawayBoxes,
            reservedLocationCount,
            inwardExceptionLines + pulloutExceptionLines,
            todayInwardTransactions,
            todayInwardBoxes,
            todayConfirmedBoxes,
            todayPulloutTransactions,
            todayPickedBoxes,
            todayPulloutBoxes,
            fullLocationCount,
            freeCapacityBoxes,
            lowStockLocationCount,
            emptyLocations.Count,
            emptyCapacityBoxes,
            defaultPalletCapacity,
            virtualLocationsInUse,
            virtualStockBoxes,
            putawayQueueTransactions,
            todayLoadingCompleted.Count,
            todayLoadingCompleted.Sum(t => t.Boxes));
    }
}
