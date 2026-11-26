using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.CycleCount;

/// <summary>Closing a cycle count by itself, so the Inward / Pullout freeze never outlives the work: when every rack has been submitted and
/// reviewed, and (for a batch scheduled to release the freeze at its end) when Schedule To has passed.</summary>
public static class CycleCountAutoClose
{
    public const string SystemUserName = "System (auto-close)";

    /// <summary>True when nothing is left to count or review: no rack is still open and every submitted rack's review is done.</summary>
    public static async Task<bool> IsCompletelyReviewedAsync(IApplicationDbContext db, CycleCountBatch batch, CancellationToken cancellationToken)
    {
        if (batch.Racks.Any(r => r.Status == CycleCountRackStatus.Open)) return false;
        var reviews = await db.CycleCountReviews.AsNoTracking().Where(r => r.CycleCountBatchId == batch.Id).Select(r => r.Status).ToListAsync(cancellationToken);
        return reviews.Count > 0 && reviews.All(s => s == CycleCountReviewStatus.Reviewed);
    }

    /// <summary>Closes an open batch whose racks are all submitted (or excluded) and reviewed, applying its counts to stock. Returns true when
    /// it closed it.</summary>
    public static Task<bool> CloseIfReviewedAsync(
        IApplicationDbContext db, IStockPostingService posting, IUnitOfWork uow, int batchId, ICurrentUserService user, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        uow.ExecuteInTransactionAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            var batch = await db.CycleCountBatches.IgnoreQueryFilters().Include(b => b.Racks).FirstAsync(b => b.Id == batchId, ct);
            if (!CycleCountBatch.IsOpen(batch.Status) || !await IsCompletelyReviewedAsync(db, batch, ct)) return false;
            var previous = batch.Status;
            await CycleCountPosting.ApplyAsync(db, posting, batch, user, now, ct);
            batch.Status = CycleCountBatchStatus.Closed;
            batch.ActualEndAt = now;
            CycleCountRules.Touch(batch, user, now);
            CycleCountRules.AddHistory(db, batch, CycleCountActions.AutoClosed, user, now, previous.ToString(), CycleCountBatchStatus.Closed.ToString(),
                "Every rack was submitted and reviewed, so the cycle count was closed automatically.");
            await db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);

    /// <summary>Closes every open batch that asked for its freeze to end with Schedule To and whose Schedule To has passed, applying everything
    /// counted to stock (submitted or not); uncounted cards are left out. Returns the batches closed. Runs without a signed-in user (the
    /// background service), so <paramref name="db"/> and <paramref name="posting"/> must be able to see every warehouse.</summary>
    public static async Task<IReadOnlyList<CycleCountBatch>> CloseEndedBatchesAsync(
        IApplicationDbContext db, IStockPostingService posting, IUnitOfWork uow, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ids = await db.CycleCountBatches.IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.AutoReleaseFreezeAtScheduleEnd && b.ScheduleTo <= now
                && (b.Status == CycleCountBatchStatus.Scheduled || b.Status == CycleCountBatchStatus.InProgress || b.Status == CycleCountBatchStatus.Extended
                    || b.Status == CycleCountBatchStatus.PartiallyClosed || b.Status == CycleCountBatchStatus.PendingReview))
            .Select(b => b.Id).ToListAsync(cancellationToken);
        var system = new SystemUser();
        var closed = new List<CycleCountBatch>();
        Exception? failure = null;
        foreach (var id in ids)
        {
            try
            {
                var batch = await uow.ExecuteInTransactionAsync(async ct =>
                {
                    db.ChangeTracker.Clear();
                    var b = await db.CycleCountBatches.IgnoreQueryFilters().Include(x => x.Racks).FirstAsync(x => x.Id == id, ct);
                    if (!CycleCountBatch.IsOpen(b.Status) || b.ScheduleTo > now) return null;
                    var previous = b.Status;
                    var result = await CycleCountPosting.ApplyAsync(db, posting, b, system, now, ct);
                    b.Status = CycleCountBatchStatus.Closed;
                    b.ActualEndAt = now;
                    CycleCountRules.Touch(b, system, now);
                    CycleCountRules.AddHistory(db, b, CycleCountActions.AutoClosed, system, now, previous.ToString(), CycleCountBatchStatus.Closed.ToString(),
                        $"Schedule To has passed, so the cycle count was closed automatically. {result.AppliedCards} counted card(s) were applied to stock "
                        + $"({result.UnsubmittedCards} of them not submitted); {result.ExcludedPendingCards} uncounted card(s) were left unchanged.");
                    await db.SaveChangesAsync(ct);
                    return b;
                }, cancellationToken);
                if (batch is not null) closed.Add(batch);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failure ??= ex; // one batch that cannot close must not hold back the others
            }
        }

        if (failure is not null && closed.Count == 0) throw failure;
        return closed;
    }

    private sealed class SystemUser : ICurrentUserService
    {
        public string? UserId => null;
        public string? UserName => SystemUserName;
        public bool IsInRole(string role) => false;
        public IReadOnlyList<string> Roles => [];
    }
}
