using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.CycleCount.Commands;

/// <summary>Submits the counted cards of one rack, in full or in parts, in one transaction. It only records the counts: stock is corrected when
/// the cycle count closes (<see cref="CycleCountPosting"/>). A rack stays open until all its Good stock cards are counted.</summary>
[RequiresPermission(PermissionKeys.CycleCount.Submit)]
public sealed record SubmitCycleCountRackCommand(int BatchId, string RackCode) : IRequest<CycleCountSubmitResultDto>;

public sealed class SubmitCycleCountRackHandler(
    IApplicationDbContext db, IWarehouseAccessService access, IUnitOfWork uow,
    IDateTimeProvider clock, ICurrentUserService user, IRealtimeNotificationService notifications)
    : IRequestHandler<SubmitCycleCountRackCommand, CycleCountSubmitResultDto>
{
    public async Task<CycleCountSubmitResultDto> Handle(SubmitCycleCountRackCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await uow.ExecuteInTransactionAsync(ct => RunAsync(request, ct), cancellationToken);
            if (!result.AlreadySubmitted && !result.IsPartial)
            {
                var now = clock.UtcNow;
                await CycleCountNotify.PublishAsync(notifications, now, "Cycle count submitted",
                    $"{result.BatchNumber} rack {result.RackCode} was submitted and is waiting for review.", url: "/cycle-count/review", cancellationToken: cancellationToken, excludeUserId: user.UserId);
            }

            return result;
        }
        catch (DbUpdateConcurrencyException)
        {
            // A second submit (double click, retry after a network failure, another user) got there first: nothing was posted twice.
            db.ChangeTracker.Clear();
            var batch = await CycleCountRules.LoadBatchAsync(db, access, request.BatchId, cancellationToken);
            var rack = CycleCountCounting.FindRack(batch, request.RackCode);
            if (rack.Status == CycleCountRackStatus.Submitted)
            {
                return await AlreadySubmittedAsync(batch, rack.RackCode, cancellationToken);
            }

            throw new InvalidOperationException("This rack was changed by another user while submitting. Please refresh and try again.");
        }
    }

    private async Task<CycleCountSubmitResultDto> AlreadySubmittedAsync(CycleCountBatch batch, string rackCode, CancellationToken cancellationToken)
    {
        var cards = await db.CycleCountCards.AsNoTracking()
            .Where(c => c.CycleCountBatchId == batch.Id && c.RackCode == rackCode && !c.IsExcluded).Select(c => c.State).ToListAsync(cancellationToken);
        return new CycleCountSubmitResultDto(batch.BatchNumber, rackCode, true, cards.Count(s => s == CycleCountCardState.Verified),
            cards.Count(s => s == CycleCountCardState.Corrected), 0, batch.Status);
    }

    private async Task<CycleCountSubmitResultDto> RunAsync(SubmitCycleCountRackCommand request, CancellationToken cancellationToken)
    {
        var batch = await CycleCountRules.LoadBatchAsync(db, access, request.BatchId, cancellationToken);
        var rack = CycleCountCounting.FindRack(batch, request.RackCode);
        // Re-read both rows: a long-lived Blazor scope may hold a stale copy from before another submit.
        await db.Entry(rack).ReloadAsync(cancellationToken);
        await db.Entry(batch).ReloadAsync(cancellationToken);
        if (rack.Status == CycleCountRackStatus.Submitted)
        {
            return await AlreadySubmittedAsync(batch, rack.RackCode, cancellationToken);
        }

        if (rack.Status == CycleCountRackStatus.Excluded) throw new InvalidOperationException("This rack was excluded from the cycle count.");
        CycleCountCounting.EnsureCounting(batch);

        var cards = await db.CycleCountCards
            .Where(c => c.CycleCountBatchId == batch.Id && c.RackCode == rack.RackCode && !c.IsExcluded)
            .ToListAsync(cancellationToken);
        foreach (var card in cards) await db.Entry(card).ReloadAsync(cancellationToken);
        var counted = cards.Where(c => c.State != CycleCountCardState.Pending).ToList();
        var toSubmit = counted.Where(c => c.SubmittedAt == null).ToList();
        // Good stock decides whether the rack is complete. Damaged stock is optional: damage cards nobody counted are left out and the damaged stock stays as it is.
        var pending = cards.Count(c => c.State == CycleCountCardState.Pending && c.SystemStockSubtypeId != LocationSubtypeIds.Damage);
        var complete = pending == 0 && counted.Count > 0;
        if (counted.Count == 0) throw new InvalidOperationException("There are no counted cards to submit for this rack.");
        if (toSubmit.Count == 0 && !complete)
        {
            // A repeated partial submit (double click, retry): everything counted is already submitted.
            return new CycleCountSubmitResultDto(batch.BatchNumber, rack.RackCode, true, counted.Count(c => c.State == CycleCountCardState.Verified),
                counted.Count(c => c.State == CycleCountCardState.Corrected), 0, batch.Status, true, cards.Count - counted.Count);
        }

        var now = clock.UtcNow;
        foreach (var card in toSubmit)
        {
            card.SubmittedAt = now;
            card.SubmittedByUserId = user.UserId;
            card.SubmittedByUserName = user.UserName;
            card.DifferenceBoxes = (card.PhysicalQuantityBoxes ?? 0) - card.SystemQuantityBoxes;
            card.RowVersion++;
        }

        var uncountedDamage = complete ? cards.Where(c => c.State == CycleCountCardState.Pending).ToList() : [];
        foreach (var card in uncountedDamage)
        {
            card.IsExcluded = true;
            card.RowVersion++;
        }

        // A partly counted rack stays open: the rest can be counted and submitted later, and what was submitted can still be corrected.
        if (complete)
        {
            rack.Status = CycleCountRackStatus.Submitted;
            rack.SubmittedAt = now;
            rack.SubmittedByUserId = user.UserId;
            rack.SubmittedByUserName = user.UserName;
            db.CycleCountReviews.Add(new CycleCountReview { CycleCountBatchId = batch.Id, RackCode = rack.RackCode, Status = CycleCountReviewStatus.PendingReview, CreatedAt = now, CreatedByUserId = user.UserId });
            if (batch.Racks.All(r => r.Status != CycleCountRackStatus.Open))
            {
                batch.Status = CycleCountBatchStatus.PendingReview;
            }
        }

        rack.RowVersion++;
        CycleCountRules.Touch(batch, user, now);
        var verified = toSubmit.Count(c => c.State == CycleCountCardState.Verified);
        var corrected = toSubmit.Count(c => c.State == CycleCountCardState.Corrected);
        var remaining = complete ? 0 : cards.Count - counted.Count;
        CycleCountRules.AddHistory(db, batch, CycleCountActions.Submitted, user, now, null,
            $"{(complete ? "Rack submitted" : "Partially submitted")}: {verified} verified, {corrected} corrected"
            + (complete ? string.Empty : $", {remaining} card(s) still to count")
            + "; stock is corrected when the cycle count closes"
            + (uncountedDamage.Count > 0 ? $"; {uncountedDamage.Count} damage card(s) were not counted and the damaged stock stays unchanged" : string.Empty), rackCode: rack.RackCode);
        await db.SaveChangesAsync(cancellationToken);
        return new CycleCountSubmitResultDto(batch.BatchNumber, rack.RackCode, false, verified, corrected, 0, batch.Status, !complete, remaining);
    }
}
