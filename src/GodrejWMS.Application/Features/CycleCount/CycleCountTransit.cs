using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Inward;
using GodrejWMS.Application.Features.StockMaster;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.CycleCount;

/// <summary>Book stock of one location + material + PKM (Good stock) and the part of it that is in transit.</summary>
/// <param name="Book">Stock in the books.</param>
/// <param name="GitIn">In the book but still on the inward vehicle (put-away not submitted): not on the rack.</param>
/// <param name="GitOut">Already out of the book but still on the rack (pick not submitted).</param>
public sealed record CycleCountCellFlow(decimal Book, decimal GitIn, decimal GitOut, IReadOnlyList<string> GitInReferences, IReadOnlyList<string> GitOutReferences)
{
    public static readonly CycleCountCellFlow Empty = new(0m, 0m, 0m, [], []);

    /// <summary>What the counter should find on the rack.</summary>
    public decimal Expected => Book - GitIn + GitOut;
}

/// <summary>
/// Lets a cycle count run while inward put-aways and pullout picks are still open. Stock is posted when an inward or pullout is uploaded, so
/// the book and the rack differ until the picker submits:
/// <list type="bullet">
/// <item>Expected on the rack = book − GIT-IN + GIT-OUT.</item>
/// <item>At close, new book = counted + GIT-IN − GIT-OUT (both as they were when the card was counted) + stock postings after counting.</item>
/// </list>
/// The open requests carry on after the count without being rejected and uploaded again. GIT-IN and GIT-OUT are the same figures the
/// Current Inventory report shows (<see cref="StockFlowStatus"/>).
/// </summary>
public static class CycleCountTransit
{
    public static async Task<Dictionary<(int PositionId, int MaterialId, int Pkm), CycleCountCellFlow>> LoadAsync(
        IApplicationDbContext db, IReadOnlyCollection<int> positionIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(int, int, int), CycleCountCellFlow>();
        if (positionIds.Count == 0) return result;
        var ids = positionIds.Distinct().ToList();

        var book = await db.StockBatches.AsNoTracking()
            .Where(b => ids.Contains(b.PalletPositionId) && b.StockSubtypeId == LocationSubtypeIds.Good)
            .GroupBy(b => new { b.PalletPositionId, b.MaterialId, b.MfgMonth })
            .Select(g => new { g.Key.PalletPositionId, g.Key.MaterialId, g.Key.MfgMonth, Quantity = g.Sum(b => b.QuantityBoxes) })
            .ToListAsync(cancellationToken);

        // Same rows as StockFlowStatus.PendingPutawayByCellAsync, with the GRN.
        var putaways = await db.InwardPutaways.AsNoTracking()
            .Where(p => ids.Contains(p.PalletPositionId) && p.IsConfirmed && !p.IsPickerPlaced && !p.IsExcludedLocked && p.ExcludedLocation == null
                && p.QuantityBoxes > 0 && p.InwardTransactionLine.MfgMonth != null
                && !p.InwardTransactionLine.InwardTransaction.IsRejected && p.InwardTransactionLine.InwardTransaction.PostedAt != null)
            .Select(p => new
            {
                p.PalletPositionId, p.InwardTransactionLine.MaterialId, MfgMonth = p.InwardTransactionLine.MfgMonth!.Value, p.QuantityBoxes,
                p.InwardTransactionLine.InwardTransaction.ReferenceNumber
            })
            .ToListAsync(cancellationToken);

        // Same rows as StockFlowStatus.OpenPicksAsync, with the pullout.
        var picks = await db.PulloutPicks.AsNoTracking()
            .Where(p => ids.Contains(p.PalletPositionId) && p.PickedAt == null && p.QuantityBoxes > 0
                && p.PulloutTransactionLine.PulloutTransaction.IsConfirmed && !p.PulloutTransactionLine.PulloutTransaction.IsRejected
                && p.PulloutTransactionLine.PulloutTransaction.UploadHash != null && p.PulloutTransactionLine.PulloutTransaction.ConfirmedAt == null)
            .Select(p => new { p.PalletPositionId, p.PulloutTransactionLine.MaterialId, p.MfgMonth, p.QuantityBoxes, p.PulloutTransactionLine.PulloutTransaction.ReferenceNumber })
            .ToListAsync(cancellationToken);
        var reserved = await ReservedOnVehicleAsync(db, ids, cancellationToken);

        var keys = book.Select(b => (b.PalletPositionId, b.MaterialId, b.MfgMonth))
            .Concat(putaways.Select(p => (p.PalletPositionId, p.MaterialId, p.MfgMonth)))
            .Concat(picks.Select(p => (p.PalletPositionId, p.MaterialId, p.MfgMonth)))
            .Distinct();
        foreach (var key in keys)
        {
            var bookQuantity = book.Where(b => (b.PalletPositionId, b.MaterialId, b.MfgMonth) == key).Sum(b => b.Quantity);
            var inward = putaways.Where(p => (p.PalletPositionId, p.MaterialId, p.MfgMonth) == key).ToList();
            var outward = picks.Where(p => (p.PalletPositionId, p.MaterialId, p.MfgMonth) == key).ToList();
            // Capped at the book: moves, picks and adjustments can have taken some of the put-away's boxes since.
            var (_, gitIn) = StockFlowStatus.Split(bookQuantity, inward.Sum(p => p.QuantityBoxes));
            // Per pullout: the part of its open picks that is on the rack. Boxes it takes straight from an inward vehicle (PICK-RESERVED) are not.
            var onRack = outward.GroupBy(p => p.ReferenceNumber)
                .Select(g => (Reference: g.Key, Boxes: Math.Max(0m, g.Sum(p => p.QuantityBoxes) - reserved.GetValueOrDefault((key.PalletPositionId, key.MaterialId, key.MfgMonth, g.Key)))))
                .Where(x => x.Boxes > 0).ToList();
            var gitOut = onRack.Sum(x => x.Boxes);
            if (bookQuantity <= 0 && gitOut <= 0) continue;
            result[key] = new CycleCountCellFlow(bookQuantity, gitIn, gitOut,
                gitIn > 0 ? inward.Select(p => p.ReferenceNumber).Distinct().Order().ToList() : [],
                onRack.Select(x => x.Reference).Order().ToList());
        }

        return result;
    }

    /// <summary>Inward boxes a pullout takes straight from the vehicle (PICK-RESERVED put-aways), per cell and pullout. They are never racked.</summary>
    private static async Task<Dictionary<(int PositionId, int MaterialId, int Pkm, string Pullout), decimal>> ReservedOnVehicleAsync(
        IApplicationDbContext db, List<int> positionIds, CancellationToken cancellationToken)
    {
        var prefix = PutawayPickReservation.ReasonFor(string.Empty);
        var rows = await db.InwardPutaways.AsNoTracking()
            .Where(p => positionIds.Contains(p.PalletPositionId) && p.ExcludedLocation == PutawayPickReservation.Label && p.OverrideReason != null
                && p.QuantityBoxes > 0 && p.InwardTransactionLine.MfgMonth != null && !p.InwardTransactionLine.InwardTransaction.IsRejected)
            .Select(p => new { p.PalletPositionId, p.InwardTransactionLine.MaterialId, MfgMonth = p.InwardTransactionLine.MfgMonth!.Value, p.QuantityBoxes, p.OverrideReason })
            .ToListAsync(cancellationToken);
        return rows.Where(r => r.OverrideReason!.StartsWith(prefix, StringComparison.Ordinal))
            .GroupBy(r => (r.PalletPositionId, r.MaterialId, r.MfgMonth, r.OverrideReason![prefix.Length..]))
            .ToDictionary(g => g.Key, g => g.Sum(r => r.QuantityBoxes));
    }

    /// <summary>A pick reduced because the cycle count found fewer boxes on the rack than were waiting to be picked.</summary>
    public sealed record ReducedPick(string PulloutReference, decimal Boxes);

    /// <summary>
    /// Case C: the count found fewer boxes in a cell than its open picks still expect there (e.g. 2 found, 5 waiting to be picked). The book
    /// cannot go below zero, and a pick that stays at 5 would later be short-picked and hand 3 boxes that do not exist back to the book. So the
    /// open picks of the cell are reduced by the boxes that are not there (up to <paramref name="boxes"/>), as if the picker had found fewer:
    /// the pullout line becomes Partial / Failed with a remark. Only the part of a pick that is on the rack is reduced (never boxes it takes
    /// from an inward vehicle). No stock posting: those boxes were already out of the book. Returns what was reduced, per pullout.
    /// </summary>
    public static async Task<List<ReducedPick>> ReduceOpenPicksAsync(
        IApplicationDbContext db, int positionId, int materialId, int pkm, decimal boxes, string locationCode, string batchNumber, CancellationToken cancellationToken)
    {
        var reduced = new List<ReducedPick>();
        if (boxes <= 0) return reduced;

        var picks = await db.PulloutPicks
            .Include(p => p.PulloutTransactionLine).ThenInclude(l => l.PulloutTransaction)
            .Where(p => p.PalletPositionId == positionId && p.MfgMonth == pkm && p.PickedAt == null && p.QuantityBoxes > 0
                && p.PulloutTransactionLine.MaterialId == materialId
                && p.PulloutTransactionLine.PulloutTransaction.IsConfirmed && !p.PulloutTransactionLine.PulloutTransaction.IsRejected
                && p.PulloutTransactionLine.PulloutTransaction.UploadHash != null && p.PulloutTransactionLine.PulloutTransaction.ConfirmedAt == null)
            .OrderBy(p => p.Id)
            .ToListAsync(cancellationToken);
        if (picks.Count == 0) return reduced;
        var reserved = await ReservedOnVehicleAsync(db, [positionId], cancellationToken);

        foreach (var pullout in picks.GroupBy(p => p.PulloutTransactionLine.PulloutTransaction))
        {
            if (boxes <= 0) break;
            var transaction = pullout.Key;
            var onRack = Math.Max(0m, pullout.Sum(p => p.QuantityBoxes) - reserved.GetValueOrDefault((positionId, materialId, pkm, transaction.ReferenceNumber)));
            var fromPullout = 0m;
            foreach (var pick in pullout)
            {
                var cut = Math.Min(Math.Min(pick.QuantityBoxes, boxes), onRack - fromPullout);
                if (cut <= 0) break;
                boxes -= cut;
                fromPullout += cut;
                var line = pick.PulloutTransactionLine;
                pick.QuantityBoxes -= cut;
                if (pick.QuantityBoxes <= 0) db.PulloutPicks.Remove(pick);
                line.PickedQuantityBoxes -= cut;
                line.Status = line.PickedQuantityBoxes >= line.RequestedQuantityBoxes
                    ? AllocationStatus.Fulfilled
                    : line.PickedQuantityBoxes > 0 ? AllocationStatus.Partial : AllocationStatus.Failed;
                line.Remarks = $"{cut:0.###} box(es) of the planned pick were not found at {locationCode} by cycle count {batchNumber}.";
            }

            if (fromPullout > 0)
            {
                transaction.RowVersion++;
                reduced.Add(new ReducedPick(transaction.ReferenceNumber, fromPullout));
            }
        }

        return reduced;
    }

    /// <summary>The cell a card's transit figures belong to: its system cell, or for a card the system did not list (found stock), the cell
    /// it was counted into. Damaged stock is never in transit.</summary>
    public static (int PositionId, int MaterialId, int Pkm)? CellOf(CycleCountCard card)
    {
        if (card.SystemMaterialId is { } sm && card.SystemMfgMonth is { } sp)
        {
            return card.SystemStockSubtypeId == LocationSubtypeIds.Good ? (card.PalletPositionId, sm, sp) : null;
        }

        return card.PhysicalMaterialId is { } pm && card.PhysicalMfgMonth is { } pp && (card.PhysicalStockSubtypeId ?? LocationSubtypeIds.Good) == LocationSubtypeIds.Good
            ? (card.PalletPositionId, pm, pp)
            : null;
    }

    /// <summary>Takes the cell's figures as they are now (called when the card is counted): book, GIT-IN, GIT-OUT and, for a card the system
    /// listed, the expected quantity the count is compared with.</summary>
    public static async Task<CycleCountCellFlow> SnapshotAsync(IApplicationDbContext db, CycleCountCard card, CancellationToken cancellationToken)
    {
        if (CellOf(card) is not { } cell)
        {
            return CycleCountCellFlow.Empty;
        }

        var flows = await LoadAsync(db, [cell.PositionId], cancellationToken);
        var flow = flows.GetValueOrDefault(cell) ?? CycleCountCellFlow.Empty;
        card.GitInBoxes = flow.GitIn;
        card.GitOutBoxes = flow.GitOut;
        if (card.SystemMaterialId is not null)
        {
            card.BookQuantityBoxes = flow.Book;
            card.SystemQuantityBoxes = flow.Expected;
        }

        return flow;
    }
}
