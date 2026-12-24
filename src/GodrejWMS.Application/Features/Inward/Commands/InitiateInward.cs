using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.CycleCount;
using GodrejWMS.Application.Features.Inward.Dtos;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Inward.Commands;

/// <summary>Initiate Unloading: does for a pending GRN exactly what an upload used to do at once - the put-away engine allocates
/// every stored line (with virtual overflow), a line with a PKM is posted to stock and shows as GIT-IN until the picker submits it,
/// a line without a PKM becomes a reservation. All in one transaction: on any failure nothing is kept and the GRN stays pending.
/// A second Initiate (also one racing this one) changes nothing and gets "This order has already been initiated.".</summary>
[RequiresPermission(PermissionKeys.Inward.InitiateUnloading)]
public sealed record InitiateInwardCommand(int TransactionId) : IRequest<InwardResultDto>;

public sealed class InitiateInwardHandler(
    IApplicationDbContext db,
    IInwardPlacementService placement,
    IUnitOfWork uow,
    IDateTimeProvider clock,
    ICurrentUserService currentUser) : IRequestHandler<InitiateInwardCommand, InwardResultDto>
{
    public Task<InwardResultDto> Handle(InitiateInwardCommand request, CancellationToken cancellationToken) =>
        InwardSubmissionLogic.RunOrderAsync(uow, ct => RunAsync(request, ct), cancellationToken);

    private async Task<InwardResultDto> RunAsync(InitiateInwardCommand request, CancellationToken cancellationToken)
    {
        var transaction = await db.InwardTransactions
            .Include(t => t.Lines).ThenInclude(l => l.Material)
            .Include(t => t.UnsavedLines)
            .FirstOrDefaultAsync(t => t.Id == request.TransactionId, cancellationToken)
            ?? throw new NotFoundException("Inward order", request.TransactionId);
        // A long-lived Blazor scope may hold an old copy: decide on the row as it is now.
        await db.Entry(transaction).ReloadAsync(cancellationToken);

        if (transaction.IsRejected)
        {
            throw new InvalidOperationException("This GRN has been rejected.");
        }

        if (transaction.Status != OrderStatus.Draft)
        {
            throw new InvalidOperationException(OrderGuards.AlreadyInitiated);
        }

        // Stock must stand still while the warehouse is being cycle-counted.
        await CycleCountFreeze.EnsureNotFrozenAsync(db, clock, transaction.WarehouseId, cancellationToken);

        // A duplicate file is refused at upload (against pending and started orders alike), so it is not checked again here; two manual entries
        // of the same lines are allowed, as before.

        // Claim the order first: the header's row version makes a second Initiate running at the same time fail on its first save
        // (it is then retried, re-reads the header and sees it Started).
        var now = clock.UtcNow;
        transaction.Status = OrderStatus.Started;
        transaction.UploadHash = transaction.UploadFingerprint;
        transaction.InitiatedAt = now;
        transaction.InitiatedByUserId = currentUser.UserId;
        transaction.InitiatedByUserName = currentUser.UserName;
        transaction.RowVersion++;
        await db.SaveChangesAsync(cancellationToken);

        var resultLines = new List<InwardLineResultDto>();
        // The same deterministic order the upload used: material code, design type, PKM (oldest first).
        var ordered = transaction.Lines
            .Where(l => l.Status == AllocationStatus.Pending)
            .OrderBy(l => l.Material.MaterialNumber)
            .ThenBy(l => l.Material.DesignType, StringComparer.Ordinal)
            .ThenBy(l => l.MfgMonth ?? int.MaxValue)
            .ToList();
        foreach (var line in ordered)
        {
            var placed = await placement.PlaceExistingLineAsync(transaction, line, line.Material, transaction.WarehouseId, cancellationToken);
            resultLines.Add(new InwardLineResultDto(
                line.Material.MaterialNumber,
                line.Material.Description,
                line.MfgMonth is { } pkm ? MfgMonthParser.Format(pkm) : "No PKM",
                line.RequestedQuantityBoxes,
                placed.Allocation.AllocatedQuantityBoxes,
                placed.Allocation.Status,
                placed.Allocation.Remarks,
                placed.Placed
                    .OrderBy(r => r.LocationCode)
                    .Select(r => new InwardAllocationLineDto(
                        r.LocationCode, r.Putaway.QuantityBoxes, r.Reason,
                        IsConfirmed: r.Putaway.IsConfirmed, PutawayId: r.Putaway.Id, IsVirtual: r.IsVirtual))
                    .ToList(),
                IsConfirmed: transaction.IsPkmless ? line.Putaways.Count == 0 : line.Putaways.All(p => p.IsConfirmed)));
        }

        // Lines whose material is not in the master were never stored as lines: they stay listed as failed, as the upload result showed them.
        foreach (var unsaved in transaction.UnsavedLines.Where(u => u.Kind == Domain.Entities.InwardUnsavedLineKind.UnknownMaterial))
        {
            resultLines.Add(new InwardLineResultDto(
                long.TryParse(unsaved.CodeText, out var code) ? code : 0,
                InwardDownloadMapper.NameOrPlaceholder(unsaved.Description),
                unsaved.MfgMonth is { } unsavedPkm ? MfgMonthParser.Format(unsavedPkm) : "No PKM",
                unsaved.QuantityBoxes, 0, AllocationStatus.Failed, unsaved.Reason, [], IsConfirmed: true));
        }

        await db.SaveChangesAsync(cancellationToken);
        return new InwardResultDto(
            transaction.Id, transaction.ReferenceNumber, transaction.CreatedAt, resultLines,
            IsConfirmed: resultLines.All(l => l.IsConfirmed),
            VehicleNumber: transaction.VehicleNumber,
            LrNumber: transaction.LrNumber,
            UploadHeaderJson: transaction.UploadHeaderJson,
            ReceivedFrom: transaction.ReceivedFrom,
            UnsavedLines: InwardUnsavedLineMapper.From(transaction));
    }
}
