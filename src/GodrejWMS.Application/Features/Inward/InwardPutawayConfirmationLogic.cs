using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Inward;

/// <summary>
/// Shared confirmation logic for a single put-away, used by both <c>ConfirmInwardPutaway</c>
/// (confirms every pending line in a transaction at once) and <c>ConfirmSingleInwardPutaway</c>
/// (confirms one recommended location at a time, for the mobile Putaway Execution screen).
/// Re-validates against the CURRENT database state, not the assumptions the recommendation was
/// made under, since another user's confirmation, reroute, or a location edit may have changed
/// things since this put-away was reserved.
/// </summary>
internal static class InwardPutawayConfirmationLogic
{
    public static async Task ConfirmAsync(
        IApplicationDbContext db,
        IStockPostingService posting,
        InwardTransactionLine line,
        InwardPutaway putaway,
        IDateTimeProvider clock,
        ICurrentUserService currentUser,
        CancellationToken cancellationToken)
    {
        if (line.MfgMonth is null)
        {
            throw new InvalidOperationException(
                "This line has no PKM assigned yet (submitted through Inward without PKM) and cannot be confirmed into inventory until one is set.");
        }

        var position = putaway.PalletPosition;

        if (!position.IsActive)
        {
            throw new InvalidOperationException(
                $"Location {position.LocationCode} is no longer active and cannot receive this put-away. Re-route it to a new location.");
        }

        if (line.Material.RequirePreferredZone && line.Material.PreferredZoneTypeId.HasValue && position.ZoneTypeId != line.Material.PreferredZoneTypeId.Value)
        {
            throw new InvalidOperationException(
                $"Location {position.LocationCode} is outside this SKU's required zone and cannot be confirmed. Re-route it to a new location.");
        }

        // A location the Picker chose on the floor is taken as physical fact: it may hold other materials or PKMs and may
        // already be full, so the checks below only guard system-suggested locations.
        if (putaway.IsPickerPlaced)
        {
            await AddStockAsync(posting, line, putaway, position, cancellationToken);
            Close(putaway, clock, currentUser);
            return;
        }

        // Book stock now in the location (and, on a floor location, boxes still waiting to be picked there). The storage rule is
        // not rechecked: it was applied when the location was suggested or chosen, possibly with a supervisor's override.
        var rules = await StorageRules.LoadAsync(db, [line.MaterialId], cancellationToken);
        var contents = await db.StockBatches
            .AsNoTracking()
            .Where(b => b.PalletPositionId == putaway.PalletPositionId && b.QuantityBoxes > 0)
            .Select(b => new LocationContent(b.MaterialId, b.MfgMonth, b.QuantityBoxes))
            .ToListAsync(cancellationToken);
        if ((await StorageGuard.WaitingPicksAsync(db, rules, [position], cancellationToken)).TryGetValue(position.Id, out var waiting))
        {
            contents.AddRange(waiting);
        }

        if (StorageGuard.MixingProblem(rules, position, line.MaterialId, line.MfgMonth, contents) is { } mixing)
        {
            throw new InvalidOperationException(
                mixing.Replace("already holds", "now holds").TrimEnd('.') + " and cannot receive this put-away. Re-route it to a new location.");
        }

        await StorageGuard.LoadContentMaterialsAsync(db, rules, contents, cancellationToken);
        var free = StorageGuard.SpareBoxes(rules, position, line.MaterialId, contents);
        if (free < putaway.QuantityBoxes)
        {
            throw new InvalidOperationException(
                $"Location {position.LocationCode} no longer has enough free capacity to confirm {putaway.QuantityBoxes:0.###} box(es) " +
                $"(only {Math.Max(0, free):0.###} available now - another confirmation may have used it first). Re-route it to a new location.");
        }

        await AddStockAsync(posting, line, putaway, position, cancellationToken);
        Close(putaway, clock, currentUser);
    }

    /// <summary>Posts the boxes into inventory through the shared posting service (stock, ledger, virtual-location bookkeeping).</summary>
    private static async Task AddStockAsync(IStockPostingService posting, InwardTransactionLine line, InwardPutaway putaway, PalletPosition position, CancellationToken cancellationToken)
    {
        await posting.ApplyAsync(
            new StockPostingContext(StockLedgerEntryTypes.InwardPost, "GRN", line.InwardTransaction?.ReferenceNumber),
            [new StockChange(line.MaterialId, line.MfgMonth!.Value, position.LocationSubtypeId, position, putaway.QuantityBoxes)],
            cancellationToken);
    }

    private static void Close(InwardPutaway putaway, IDateTimeProvider clock, ICurrentUserService currentUser)
    {
        putaway.IsConfirmed = true;
        putaway.ConfirmedAt = clock.UtcNow;
        putaway.ConfirmedByUserId = currentUser.UserId;
        putaway.ConfirmedByUserName = currentUser.UserName;
        putaway.RowVersion++;
    }
}
