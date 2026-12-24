using FluentValidation;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout.Commands;

/// <summary>Where the boxes left at the pick location after a partial pick should go (e.g. 38 of 40 picked from a top-level bin, the
/// other 2 moved to a ground-level location). On a posted pullout the boxes are moved in stock the moment the picker submits, and that
/// move is final. Optional.</summary>
public sealed record PulloutRemainderMove(int DestinationPalletPositionId, decimal QuantityBoxes);

/// <summary>The Picker's confirmation of one pick of a posted pullout: the quantity really picked - fewer or more than the system
/// allocated (more is taken from what is still on the shelf at that location, never beyond it) - and, optionally, where the boxes left
/// at that location should go. It can be changed again until the pick-list is confirmed. Stock only changes when the pick-list is
/// confirmed (<see cref="ConfirmPulloutPicklistCommand"/>): a shortfall - up to the whole allocation when 0 is entered - goes back to stock, extra boxes are deducted and the chosen
/// remainder move is carried out then.</summary>
/// <param name="AcknowledgeWarning">Submit again after a storage warning on the move (over capacity, other material / PKM, level): the
/// move is then made anyway, with <paramref name="OverrideReason"/> recorded.</param>
/// <param name="MoveIsNew"><paramref name="MoveRemaining"/> is a new move of boxes standing at the pick location now - also when an
/// earlier move of this pick was already made (that one stays as it is; the two add up). Sent by the current web and mobile apps.
/// Without it (older app versions) a move equal to the one already made is read as that same move sent again.</param>
public sealed record ConfirmPulloutPickCommand(int PickId, decimal PickedQuantityBoxes, PulloutRemainderMove? MoveRemaining = null,
    bool AcknowledgeWarning = false, string? OverrideReason = null, bool MoveIsNew = false)
    : IRequest<ConfirmPulloutPickResult>;

/// <param name="ReturnedToStockBoxes">Boxes not found, which go back to stock when the pick-list is confirmed.</param>
/// <param name="MovedBoxes">Boxes that will move to <paramref name="DestinationLocationCode"/> when the pick-list is confirmed.</param>
/// <param name="AdditionalBoxes">Boxes picked beyond the allocation, which are deducted from the location's stock when the pick-list is confirmed.</param>
public sealed record ConfirmPulloutPickResult(
    string ReferenceNumber,
    decimal PickedBoxes,
    decimal ReturnedToStockBoxes,
    decimal MovedBoxes,
    decimal RemainingAtSourceBoxes,
    string? DestinationLocationCode,
    decimal AdditionalBoxes = 0,
    /// <summary>Set when nothing was saved: the move goes against a storage rule. Submit again with a reason to move the boxes anyway.</summary>
    string? Warning = null);

public sealed class ConfirmPulloutPickValidator : AbstractValidator<ConfirmPulloutPickCommand>
{
    public ConfirmPulloutPickValidator()
    {
        RuleFor(x => x.PickId).GreaterThan(0);
        // Zero is allowed: the material is not at the dock/vehicle yet (e.g. still on the inward truck), so the picker skips it and every
        // allocated box goes back to stock when the pick-list is confirmed.
        RuleFor(x => x.PickedQuantityBoxes).GreaterThanOrEqualTo(0).WithMessage("Picked quantity cannot be negative.");
        When(x => x.MoveRemaining is not null, () =>
        {
            RuleFor(x => x.MoveRemaining!.DestinationPalletPositionId).GreaterThan(0).WithMessage("Select the location to move the remaining boxes to.");
            RuleFor(x => x.MoveRemaining!.QuantityBoxes).GreaterThan(0).WithMessage("The quantity to move must be greater than zero.");
        });
    }
}

public sealed class ConfirmPulloutPickHandler(
    IApplicationDbContext db,
    IStockPostingService posting,
    IPermissionService permissions,
    IDateTimeProvider clock,
    ICurrentUserService currentUser) : IRequestHandler<ConfirmPulloutPickCommand, ConfirmPulloutPickResult>
{
    public async Task<ConfirmPulloutPickResult> Handle(ConfirmPulloutPickCommand request, CancellationToken cancellationToken)
    {
        // A picker submits picks; a supervisor (Pullout.Confirm) may submit or correct them too, in the picker's absence.
        if (!await permissions.HasPermissionAsync(PermissionKeys.Pullout.Pick, cancellationToken)
            && !await permissions.HasPermissionAsync(PermissionKeys.Pullout.Confirm, cancellationToken))
        {
            throw new InvalidOperationException("You do not have permission to confirm picks.");
        }

        var pick = await db.PulloutPicks
            .Include(p => p.PalletPosition).ThenInclude(p => p.Rack)
            .Include(p => p.PulloutTransactionLine).ThenInclude(l => l.PulloutTransaction)
            .FirstOrDefaultAsync(p => p.Id == request.PickId, cancellationToken)
            ?? throw new NotFoundException(nameof(PulloutPick), request.PickId);
        var line = pick.PulloutTransactionLine;
        var transaction = line.PulloutTransaction;
        await db.Entry(transaction).ReloadAsync(cancellationToken);
        await db.Entry(pick).ReloadAsync(cancellationToken);

        if (transaction.IsRejected)
        {
            throw new InvalidOperationException("This pullout has been rejected.");
        }

        if (transaction.IsConfirmed && (transaction.ConfirmedAt is not null || transaction.UploadHash is null))
        {
            throw new InvalidOperationException("This pick-list has already been confirmed, so its picks can no longer be changed.");
        }

        var planned = pick.QuantityBoxes;
        var source = pick.PalletPosition;

        // What is on the shelf at the pick location for this material + PKM beyond what this pick already took out.
        var onHand = await db.StockBatches.AsNoTracking()
            .Where(b => b.PalletPositionId == source.Id && b.MaterialId == line.MaterialId && b.MfgMonth == pick.MfgMonth && b.StockSubtypeId == LocationSubtypeIds.Good)
            .SumAsync(b => (decimal?)b.QuantityBoxes, cancellationToken) ?? 0m;

        // A legacy draft has not deducted its planned picks yet. Respect every other legacy
        // reservation at this cell when deciding how many boxes this pick may take.
        var otherLegacyReservations = transaction.IsConfirmed ? 0m : await db.PulloutPicks.AsNoTracking()
            .Where(p => p.Id != pick.Id
                && p.PalletPositionId == source.Id
                && p.MfgMonth == pick.MfgMonth
                && p.PulloutTransactionLine.MaterialId == line.MaterialId
                && !p.PulloutTransactionLine.PulloutTransaction.IsConfirmed
                && !p.PulloutTransactionLine.PulloutTransaction.IsRejected)
            .SumAsync(p => (decimal?)p.QuantityBoxes, cancellationToken) ?? 0m;

        // Fewer boxes than allocated go back to stock; more are taken from what is still on the shelf here (never beyond it).
        var extra = Math.Max(0m, request.PickedQuantityBoxes - planned);
        var extraAvailable = transaction.IsConfirmed
            ? onHand
            : Math.Max(0m, onHand - planned - otherLegacyReservations);
        if (extra > extraAvailable)
        {
            throw new InvalidOperationException(
                $"Only {extraAvailable:0.###} more box(es) of this material are available at {source.LocationCode}, so at most {planned + extraAvailable:0.###} can be picked here. " +
                "Use Change location to take the rest from another location.");
        }

        var shortfall = Math.Max(0m, planned - request.PickedQuantityBoxes);
        // What will be left on the shelf at the pick location once the pick-list is confirmed.
        var remaining = transaction.IsConfirmed
            ? onHand + shortfall - extra
            : Math.Max(0m, onHand - request.PickedQuantityBoxes - otherLegacyReservations);

        var moved = 0m;
        string? destinationCode = null;
        int? destinationId = null;
        PalletPosition? destination = null;
        // An applied move is final: the boxes are already standing in the other location, and nothing moves them back.
        var moveAlreadyApplied = pick.MoveAppliedAt is not null;
        var requestedMove = request.MoveRemaining;
        if (moveAlreadyApplied && requestedMove is not null && !request.MoveIsNew)
        {
            // An older app re-sends the move it shows from the last submit. That is the same move again, never a second one - but when
            // this submit also hands boxes back, the picker most likely meant to move those too, so say so instead of ignoring it.
            var sameAsApplied = requestedMove.DestinationPalletPositionId == pick.MoveToPalletPositionId
                && requestedMove.QuantityBoxes == pick.MoveQuantityBoxes;
            if (!sameAsApplied || shortfall > 0)
            {
                var movedTo = pick.MoveToPalletPositionId is int movedToId
                    ? await db.PalletPositions.AsNoTracking().Where(p => p.Id == movedToId).Select(p => p.LocationCode).FirstOrDefaultAsync(cancellationToken)
                    : null;
                throw new InvalidOperationException(
                    $"{pick.MoveQuantityBoxes:0.###} box(es) of this pick were already moved to {movedTo ?? "another location"}, and that move is final. " +
                    "Update the app to move more boxes from this pick, or submit the pick without a move.");
            }

            requestedMove = null;
        }

        // Nothing picked means nothing to carry out of the bin: a remainder move only makes sense after a real pick.
        if (requestedMove is { } move && request.PickedQuantityBoxes > 0)
        {
            if (move.QuantityBoxes > remaining)
            {
                throw new InvalidOperationException(
                    $"Only {remaining:0.###} box(es) remain at {source.LocationCode}; {move.QuantityBoxes:0.###} cannot be moved.");
            }

            destination = await db.PalletPositions.Include(p => p.Rack)
                .FirstOrDefaultAsync(p => p.Id == move.DestinationPalletPositionId, cancellationToken);
            var check = await RelocationRules.CheckDestinationAsync(
                db, destination, line.MaterialId, pick.MfgMonth, source.Id, transaction.WarehouseId, move.QuantityBoxes, cancellationToken);
            if (check.Error is not null)
            {
                throw new InvalidOperationException(check.Error);
            }

            if (check.Warning is not null)
            {
                if (!request.AcknowledgeWarning)
                {
                    return new ConfirmPulloutPickResult(transaction.ReferenceNumber, request.PickedQuantityBoxes, 0, 0, remaining, destination!.LocationCode,
                        Warning: check.Warning + " Enter a reason and submit again to move the boxes there anyway.");
                }

                if (string.IsNullOrWhiteSpace(request.OverrideReason))
                {
                    throw new InvalidOperationException("Enter a reason to move the boxes there anyway.");
                }
            }

            moved = move.QuantityBoxes;
            destinationCode = destination!.LocationCode;
            destinationId = destination.Id;
        }

        var now = clock.UtcNow;
        if (transaction.IsConfirmed)
        {
            // Boxes the picker is now taking beyond what is already counted for this pick (also: raising the quantity again after a
            // shortfall was settled): the GRN's put-away rows tagged for this pullout are reserved, and the boxes are deducted from stock
            // NOW, so the books match the shelf at once. The pick's quantity becomes what was picked, so Loading Completed deducts nothing more.
            var extraNow = request.PickedQuantityBoxes - planned;
            if (extraNow > 0)
            {
                var probe = new PulloutTransactionLine { MaterialId = line.MaterialId };
                probe.Picks.Add(new PulloutPick { PalletPositionId = source.Id, MfgMonth = pick.MfgMonth, QuantityBoxes = extraNow });
                await PutawayPickReservation.ReserveAsync(db, transaction.ReferenceNumber, [probe], now, cancellationToken);
                await posting.ApplyAsync(
                    new StockPostingContext(StockLedgerEntryTypes.PickChange, "PICK", transaction.ReferenceNumber, "Extra boxes picked"),
                    [new StockChange(line.MaterialId, pick.MfgMonth, LocationSubtypeIds.Good, source, -extraNow)], cancellationToken);
                pick.QuantityBoxes = request.PickedQuantityBoxes;
                line.PickedQuantityBoxes += extraNow;
                SetLineStatus(line);
            }

            // Boxes the picker did not find (up to all of them): they are still on the inward vehicle, or simply not there. They go back to
            // stock at the pick cell NOW, not only when the pick-list is confirmed, so the GRN's put-away rows that were tagged GIT /
            // PICK-RESERVED for this pullout open again as normal put-aways and show as GIT-IN in the stock until the picker submits them.
            if (shortfall > 0)
            {
                await PutawayPickReservation.ReleaseShortfallAsync(
                    db, transaction.ReferenceNumber, line.MaterialId, pick.MfgMonth, source.Id, shortfall, cancellationToken);
                await posting.ApplyAsync(
                    new StockPostingContext(StockLedgerEntryTypes.PickChange, "PICK", transaction.ReferenceNumber, "Picked quantity differs from the allocation"),
                    [new StockChange(line.MaterialId, pick.MfgMonth, LocationSubtypeIds.Good, source, shortfall)], cancellationToken);
                // The allocation now stands at what was really picked, as it does once the pick-list is confirmed.
                pick.QuantityBoxes = request.PickedQuantityBoxes;
                line.PickedQuantityBoxes -= shortfall;
                SetLineStatus(line);
            }

            // The remainder move happens in stock right now, in the same save as the pick (final: nothing ever moves it back).
            if (moved > 0)
            {
                await posting.ApplyAsync(
                    new StockPostingContext(StockLedgerEntryTypes.PickRelocate, "PICK", transaction.ReferenceNumber,
                        $"Remainder moved from {source.LocationCode}" + (string.IsNullOrWhiteSpace(request.OverrideReason) ? "" : $" - {request.OverrideReason!.Trim()}")),
                    [
                        new StockChange(line.MaterialId, pick.MfgMonth, LocationSubtypeIds.Good, source, -moved),
                        new StockChange(line.MaterialId, pick.MfgMonth, LocationSubtypeIds.Good, destination!, moved)
                    ],
                    cancellationToken);
                pick.MoveAppliedAt = now;
            }
        }

        // Only the picker's decision is recorded (an older unposted pullout moves stock when its pick-list is confirmed).
        pick.PickedAt = now;
        pick.PickedByUserId = currentUser.UserId;
        pick.PickedByUserName = currentUser.UserName;
        pick.PickedQuantityBoxes = request.PickedQuantityBoxes;
        if (moveAlreadyApplied)
        {
            // A further move adds to the one already made; the pick shows the total and the latest destination (each move is in the ledger).
            if (moved > 0)
            {
                pick.MoveToPalletPositionId = destinationId;
                pick.MoveQuantityBoxes = (pick.MoveQuantityBoxes ?? 0m) + moved;
                if (!string.IsNullOrWhiteSpace(request.OverrideReason))
                {
                    pick.MoveOverrideReason = request.OverrideReason.Trim();
                }
            }
        }
        else
        {
            pick.MoveToPalletPositionId = destinationId;
            pick.MoveQuantityBoxes = destinationId is null ? null : moved;
            pick.MoveOverrideReason = destinationId is null || string.IsNullOrWhiteSpace(request.OverrideReason) ? null : request.OverrideReason.Trim();
        }

        transaction.RowVersion++;
        await db.SaveChangesAsync(cancellationToken);
        return new ConfirmPulloutPickResult(
            transaction.ReferenceNumber, request.PickedQuantityBoxes, shortfall, moved, remaining - moved, destinationCode, extra);
    }

    private static void SetLineStatus(PulloutTransactionLine line)
    {
        line.Status = line.PickedQuantityBoxes >= line.RequestedQuantityBoxes
            ? AllocationStatus.Fulfilled
            : line.PickedQuantityBoxes > 0 ? AllocationStatus.Partial : AllocationStatus.Failed;
        line.Remarks = line.Status == AllocationStatus.Fulfilled
            ? null
            : $"Picker picked {line.PickedQuantityBoxes:0.###} of {line.RequestedQuantityBoxes:0.###} box(es).";
    }
}
