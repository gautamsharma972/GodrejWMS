using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.CycleCount;

public sealed record CycleCountPostingResult(int AppliedCards, int StockChanges, int ExcludedPendingCards, int UnsubmittedCards);

/// <summary>The one place a cycle count changes stock: when the batch closes. Every card that was confirmed (OK), corrected or added -
/// submitted or not - is applied through the shared stock posting service (ledger type CYCLE_COUNT, reference = the batch number); cards nobody
/// counted are excluded and their stock stays as it is. Call inside a transaction, and set the batch status in the same one.</summary>
public static class CycleCountPosting
{
    public static async Task<CycleCountPostingResult> ApplyAsync(
        IApplicationDbContext db, IStockPostingService posting, CycleCountBatch batch, ICurrentUserService user, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var all = await db.CycleCountCards.IgnoreQueryFilters().Where(c => c.CycleCountBatchId == batch.Id).ToListAsync(cancellationToken);
        var excludedRacks = batch.Racks.Where(r => r.Status == CycleCountRackStatus.Excluded).Select(r => r.RackCode.ToUpperInvariant()).ToHashSet();
        var live = all.Where(c => !c.IsExcluded && !excludedRacks.Contains(c.RackCode.ToUpperInvariant())).ToList();
        var counted = live.Where(c => c.State != CycleCountCardState.Pending).ToList();
        var pending = live.Where(c => c.State == CycleCountCardState.Pending).ToList();

        var unsubmitted = counted.Where(c => c.SubmittedAt is null).ToList();
        foreach (var card in unsubmitted)
        {
            card.SubmittedAt = now;
            card.SubmittedByUserId = user.UserId;
            card.SubmittedByUserName = user.UserName;
            card.DifferenceBoxes = (card.PhysicalQuantityBoxes ?? 0) - card.SystemQuantityBoxes;
            card.RowVersion++;
        }

        // A rack still open is finished by the close: with counts it counts as submitted (and goes to review), without any it is left out.
        var reviewed = (await db.CycleCountReviews.IgnoreQueryFilters().Where(r => r.CycleCountBatchId == batch.Id).Select(r => r.RackCode).ToListAsync(cancellationToken))
            .Select(c => c.ToUpperInvariant()).ToHashSet();
        foreach (var rack in batch.Racks.Where(r => r.Status == CycleCountRackStatus.Open).ToList())
        {
            var hasCounts = counted.Any(c => string.Equals(c.RackCode, rack.RackCode, StringComparison.OrdinalIgnoreCase));
            rack.Status = hasCounts ? CycleCountRackStatus.Submitted : CycleCountRackStatus.Excluded;
            rack.RowVersion++;
            if (!hasCounts) continue;
            rack.SubmittedAt = now;
            rack.SubmittedByUserId = user.UserId;
            rack.SubmittedByUserName = user.UserName;
            if (!reviewed.Contains(rack.RackCode.ToUpperInvariant()))
            {
                db.CycleCountReviews.Add(new CycleCountReview
                {
                    CycleCountBatchId = batch.Id, RackCode = rack.RackCode, Status = CycleCountReviewStatus.PendingReview,
                    CreatedAt = now, CreatedByUserId = user.UserId
                });
            }
        }

        var changes = await BuildChangesAsync(db, batch, counted, pending, user, now, cancellationToken);
        if (changes.Count > 0)
        {
            await posting.ApplyAsync(
                new StockPostingContext(StockLedgerEntryTypes.CycleCount, "CYCLE_COUNT", batch.BatchNumber, "Cycle count closed"),
                changes, cancellationToken);
        }

        foreach (var card in pending)
        {
            card.IsExcluded = true;
            card.RowVersion++;
        }

        if (counted.Count > 0 || pending.Count > 0)
        {
            CycleCountRules.AddHistory(db, batch, CycleCountActions.Submitted, user, now, null,
                $"Applied at close: {counted.Count} counted card(s) ({unsubmitted.Count} not submitted before), {changes.Count} stock change(s) posted; "
                + $"{pending.Count} uncounted card(s) left unchanged");
        }

        return new CycleCountPostingResult(counted.Count, changes.Count, pending.Count, unsubmitted.Count);
    }

    /// <summary>Per location and material + PKM cell covered by a counted card: the counted quantity, plus whatever stock moved in or out of
    /// the cell after it was counted (a pick, a put-away), compared with what the system holds now.</summary>
    private static async Task<List<StockChange>> BuildChangesAsync(
        IApplicationDbContext db, CycleCountBatch batch, List<CycleCountCard> counted, List<CycleCountCard> pending, ICurrentUserService user,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var changes = new List<StockChange>();
        if (counted.Count == 0) return changes;

        // Locations already corrected for this batch (racks submitted before corrections moved to the close) are not applied twice.
        var alreadyPosted = (await db.StockLedgerEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(e => e.EntryType == StockLedgerEntryTypes.CycleCount && e.ReferenceNumber == batch.BatchNumber)
                .Select(e => e.PalletPositionId).ToListAsync(cancellationToken))
            .ToHashSet();
        var toApply = counted.Where(c => !alreadyPosted.Contains(c.PalletPositionId)).ToList();
        if (toApply.Count == 0) return changes;

        var positionIds = toApply.Select(c => c.PalletPositionId).Distinct().ToList();
        var positions = await db.PalletPositions.IgnoreQueryFilters().Include(p => p.Rack)
            .Where(p => positionIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        var stock = await db.StockBatches.IgnoreQueryFilters().AsNoTracking()
            .Where(b => positionIds.Contains(b.PalletPositionId) && (b.StockSubtypeId == LocationSubtypeIds.Good || b.StockSubtypeId == LocationSubtypeIds.Damage))
            .Select(b => new { b.PalletPositionId, b.MaterialId, b.MfgMonth, b.StockSubtypeId, b.QuantityBoxes })
            .ToListAsync(cancellationToken);
        var firstCount = toApply.Min(c => c.CountedAt ?? now);
        var movements = await db.StockLedgerEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(e => positionIds.Contains(e.PalletPositionId) && e.CreatedAt >= firstCount)
            .Select(e => new { e.PalletPositionId, e.MaterialId, e.MfgMonth, e.StockSubtypeId, e.QuantityBoxes, e.CreatedAt })
            .ToListAsync(cancellationToken);

        foreach (var group in toApply.GroupBy(c => c.PalletPositionId))
        {
            // What each cell was counted to hold, and when.
            var cells = new Dictionary<(int Material, int Pkm, int Subtype), (decimal Quantity, DateTimeOffset CountedAt)>();
            void Count((int Material, int Pkm, int Subtype) key, decimal quantity, DateTimeOffset countedAt)
            {
                var cell = cells.TryGetValue(key, out var found) ? found : (Quantity: 0m, CountedAt: countedAt);
                cells[key] = (cell.Quantity + quantity, countedAt > cell.CountedAt ? countedAt : cell.CountedAt);
            }

            foreach (var card in group)
            {
                var countedAt = card.CountedAt ?? now;
                if (card.SystemMaterialId is { } sm && card.SystemMfgMonth is { } sp) Count((sm, sp, card.SystemStockSubtypeId), 0m, countedAt);
                if (CycleCountCounting.EffectiveStock(card) is { } eff) Count((eff.MaterialId, eff.Pkm, eff.SubtypeId), eff.Quantity, countedAt);
            }

            foreach (var (key, cell) in cells)
            {
                var current = stock.Where(s => s.PalletPositionId == group.Key && s.MaterialId == key.Material && s.MfgMonth == key.Pkm && s.StockSubtypeId == key.Subtype)
                    .Sum(s => s.QuantityBoxes);
                // The system lists this cell on a card nobody counted: its stock stays, and only what was counted into it is added.
                var uncounted = pending.Any(c => c.PalletPositionId == group.Key && c.SystemMaterialId == key.Material && c.SystemMfgMonth == key.Pkm && c.SystemStockSubtypeId == key.Subtype);
                decimal target;
                if (uncounted)
                {
                    target = current + cell.Quantity;
                }
                else
                {
                    var moved = movements.Where(m => m.PalletPositionId == group.Key && m.MaterialId == key.Material && m.MfgMonth == key.Pkm
                            && m.StockSubtypeId == key.Subtype && m.CreatedAt > cell.CountedAt)
                        .Sum(m => m.QuantityBoxes);
                    // Boxes in transit when the cell was counted: GIT-IN was still on the vehicle (in the book, not counted), GIT-OUT was still on
                    // the rack (counted, already out of the book). The open put-aways and picks finish later without touching the book again.
                    var transitCard = group.Where(c => CycleCountTransit.CellOf(c) == (group.Key, key.Material, key.Pkm) && key.Subtype == LocationSubtypeIds.Good)
                        .OrderByDescending(c => c.SystemMaterialId is not null).ThenByDescending(c => c.CountedAt).FirstOrDefault();
                    var gitIn = transitCard?.GitInBoxes ?? 0m;
                    var gitOut = transitCard?.GitOutBoxes ?? 0m;
                    target = cell.Quantity + gitIn - gitOut + moved;
                    if (target < 0 && key.Subtype == LocationSubtypeIds.Good)
                    {
                        // Case C: fewer boxes found than were waiting to be picked. The open picks are reduced by the missing boxes instead.
                        var location = positions[group.Key].LocationCode;
                        var cut = await CycleCountTransit.ReduceOpenPicksAsync(db, group.Key, key.Material, key.Pkm, -target, location, batch.BatchNumber, cancellationToken);
                        foreach (var pick in cut)
                        {
                            CycleCountRules.AddHistory(db, batch, CycleCountActions.PickReduced, user, now,
                                $"counted {cell.Quantity:0.###}, GIT-OUT {gitOut:0.###}", $"{pick.PulloutReference} pick reduced by {pick.Boxes:0.###}",
                                $"{location} material/PKM {MfgMonthParser.Format(key.Pkm)}: boxes waiting to be picked were not found", group.First().RackCode, group.First().Id);
                        }

                        target += cut.Sum(p => p.Boxes);
                    }

                    if (moved != 0 || target < 0)
                    {
                        CycleCountRules.AddHistory(db, batch, CycleCountActions.SnapshotDrift, user, now,
                            $"counted {cell.Quantity:0.###}" + (gitIn != 0 || gitOut != 0 ? $" (GIT-IN {gitIn:0.###}, GIT-OUT {gitOut:0.###})" : string.Empty),
                            $"moved {moved:+0.###;-0.###;0} after counting, applied {Math.Max(0m, target):0.###}",
                            $"{positions[group.Key].LocationCode} material/PKM {MfgMonthParser.Format(key.Pkm)}", group.First().RackCode, group.First().Id);
                    }

                    target = Math.Max(0m, target);
                }

                if (target != current)
                {
                    changes.Add(new StockChange(key.Material, key.Pkm, key.Subtype, positions[group.Key], target - current));
                }
            }
        }

        return changes;
    }
}
