using System.Text.Json;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.CycleCount;
using GodrejWMS.Application.Features.Inward;
using GodrejWMS.Application.Features.Pullout.Dtos;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout.Commands;

/// <summary>Initiate Loading: does for a pending pull-out exactly what an upload used to do at once - FIFO picks for every stored
/// line, PICK-RESERVED tags on GRN put-aways the picker has not placed yet, and the deduction of every pick from stock (posted on
/// initiate; the pick-list is closed later by Loading Completed). One transaction: on any failure nothing is kept and the order
/// stays pending. A second Initiate (also one racing this one) changes nothing and gets "This order has already been initiated.".</summary>
[RequiresPermission(PermissionKeys.Pullout.InitiateLoading)]
public sealed record InitiatePulloutCommand(int PulloutId) : IRequest<PulloutResultDto>;

public sealed class InitiatePulloutHandler(
    IApplicationDbContext db,
    IPulloutAllocationService allocator,
    IStockPostingService posting,
    IUnitOfWork uow,
    IDateTimeProvider clock,
    ICurrentUserService currentUser) : IRequestHandler<InitiatePulloutCommand, PulloutResultDto>
{
    public Task<PulloutResultDto> Handle(InitiatePulloutCommand request, CancellationToken cancellationToken) =>
        InwardSubmissionLogic.RunOrderAsync(uow, ct => RunAsync(request, ct), cancellationToken);

    private async Task<PulloutResultDto> RunAsync(InitiatePulloutCommand request, CancellationToken cancellationToken)
    {
        var transaction = await db.PulloutTransactions
            .Include(t => t.Lines).ThenInclude(l => l.Material)
            .Include(t => t.Lines).ThenInclude(l => l.Picks)
            .FirstOrDefaultAsync(t => t.Id == request.PulloutId, cancellationToken)
            ?? throw new NotFoundException("Pullout", request.PulloutId);
        await db.Entry(transaction).ReloadAsync(cancellationToken);

        if (transaction.IsRejected)
        {
            throw new InvalidOperationException("This pullout has been rejected.");
        }

        if (transaction.Status != OrderStatus.Draft)
        {
            throw new InvalidOperationException(OrderGuards.AlreadyInitiated);
        }

        await CycleCountFreeze.EnsureNotFrozenAsync(db, clock, transaction.WarehouseId, cancellationToken);

        // A duplicate file is refused at upload, so it is not checked again here; identical manual entries are allowed, as before.

        // The requested lines as they were uploaded (each material + destination once), planned with today's FIFO.
        var requested = transaction.Lines
            .Select(l => new SubmitPulloutLine(l.Material.MaterialNumber, l.RequestedQuantityBoxes, l.PlantName, l.Priority, l.Material.Description))
            .ToList();
        var (resultLines, proposedLines, _) = await SubmitPulloutHandler.PlanAsync(
            db, allocator, requested, transaction.WarehouseId, transaction.Id, cancellationToken);
        var warehouseAddress = await db.Warehouses.AsNoTracking()
            .Where(w => w.Id == transaction.WarehouseId)
            .Select(w => w.Address)
            .FirstOrDefaultAsync(cancellationToken);
        var result = new PulloutResultDto(transaction.ReferenceNumber, transaction.CreatedAt, resultLines,
            SubmitPulloutHandler.PulloutHeader(transaction), warehouseAddress);

        try
        {
            db.PulloutTransactionLines.RemoveRange(transaction.Lines);
            transaction.Lines = proposedLines;
            transaction.PreviewJson = JsonSerializer.Serialize(result);
            // Boxes of inward put-aways the picker has not placed yet become PICK-RESERVED (read before the deduction).
            await PutawayPickReservation.ReserveAsync(db, transaction.ReferenceNumber, proposedLines, clock.UtcNow, cancellationToken);
            // Posted on initiate: the picks are deducted from inventory right now, in this order's transaction.
            await SubmitPulloutHandler.DeductAsync(db, posting, transaction, proposedLines, cancellationToken);
            transaction.IsConfirmed = true;
            transaction.UploadHash = transaction.UploadFingerprint ?? $"INITIATED-{transaction.Id}";
            transaction.Status = OrderStatus.Started;
            transaction.InitiatedAt = clock.UtcNow;
            transaction.InitiatedByUserId = currentUser.UserId;
            transaction.InitiatedByUserName = currentUser.UserName;
            // The header's row version: a second Initiate of the same order fails here and is retried, then sees it Started.
            transaction.RowVersion++;
            await db.SaveChangesAsync(cancellationToken);
            return result with { Id = transaction.Id };
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
