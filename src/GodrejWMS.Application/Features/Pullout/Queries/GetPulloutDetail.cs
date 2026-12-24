using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Inward;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Application.Features.Pullout.Dtos;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout.Queries;

public sealed record GetPulloutDetailQuery(int Id) : IRequest<PulloutDetailDto>;

public sealed class GetPulloutDetailHandler(IApplicationDbContext db)
    : IRequestHandler<GetPulloutDetailQuery, PulloutDetailDto>
{
    public async Task<PulloutDetailDto> Handle(GetPulloutDetailQuery request, CancellationToken cancellationToken)
    {
        var transaction = await db.PulloutTransactions
            .AsNoTracking()
            .Include(t => t.Lines)
                .ThenInclude(l => l.Material)
            .Include(t => t.Lines)
                .ThenInclude(l => l.Picks)
                    .ThenInclude(p => p.PalletPosition)
            .Include(t => t.Lines)
                .ThenInclude(l => l.Picks)
                    .ThenInclude(p => p.MoveToPalletPosition)
            .FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken)
            ?? throw new NotFoundException(nameof(PulloutTransaction), request.Id);

        // Resolved live via a separate query (not Include, which would turn into an INNER JOIN on
        // this required FK and drop the transaction if the warehouse row were ever missing) and
        // not trusted from PreviewJson (older saved previews predate this field).
        var warehouseAddress = await db.Warehouses.AsNoTracking()
            .Where(w => w.Id == transaction.WarehouseId)
            .Select(w => w.Address)
            .FirstOrDefaultAsync(cancellationToken);

        // A normal draft is rendered from its saved preview. Legacy drafts can already have
        // persisted allocations, though, and picker clients need those live rows (especially
        // PickId) in order to confirm the physical picks.
        var hasPersistedPicks = transaction.Lines.Any(line => line.Picks.Count != 0);
        if (!transaction.IsConfirmed && !hasPersistedPicks && transaction.PreviewJson is not null)
        {
            var preview = System.Text.Json.JsonSerializer.Deserialize<PulloutResultDto>(transaction.PreviewJson)!;
            return new PulloutDetailDto(transaction.Id, transaction.ReferenceNumber, transaction.CreatedAt,
                preview.Lines.Select(l => new PulloutDetailLineDto(l.MaterialNumber, l.MaterialDescription,
                    l.RequestedQuantityBoxes, l.PickedQuantityBoxes, l.Status, l.Remarks, MergePicks(l.Picks), l.PlantName, l.Priority)).ToList(), false,
                transaction.IsRejected, transaction.RejectedAt, transaction.RejectedByUserName, transaction.RejectionReason,
                preview.HeaderFields, warehouseAddress)
            {
                IsPending = transaction.Status == Domain.Enums.OrderStatus.Draft
            };
        }

        // Boxes of this pullout's picks that sit on inward put-aways reserved for it (the GRN is still being unloaded / put away).
        var reservedReason = PutawayPickReservation.ReasonFor(transaction.ReferenceNumber);
        var reservedRows = transaction.IsConfirmed
            ? await db.InwardPutaways.AsNoTracking()
                .Where(p => p.ExcludedLocation == PutawayPickReservation.Label && p.OverrideReason == reservedReason
                    && !p.InwardTransactionLine.InwardTransaction.IsRejected && p.InwardTransactionLine.MfgMonth != null)
                .Select(p => new { p.InwardTransactionLine.MaterialId, Mfg = p.InwardTransactionLine.MfgMonth!.Value, p.PalletPositionId, p.QuantityBoxes })
                .ToListAsync(cancellationToken)
            : [];
        var reservedLeft = reservedRows
            .GroupBy(r => (r.MaterialId, r.Mfg, r.PalletPositionId))
            .ToDictionary(g => g.Key, g => g.Sum(r => r.QuantityBoxes));
        decimal TakeOnVehicle(int materialId, int mfgMonth, int positionId, decimal quantity)
        {
            var key = (materialId, mfgMonth, positionId);
            if (!reservedLeft.TryGetValue(key, out var left) || left <= 0)
            {
                return 0m;
            }

            var taken = Math.Min(left, quantity);
            reservedLeft[key] = left - taken;
            return taken;
        }

        var lines = transaction.Lines
            .OrderBy(l => l.Id)
            .Select(l => new PulloutDetailLineDto(
                l.Material.MaterialNumber,
                l.Material.Description,
                l.RequestedQuantityBoxes,
                l.PickedQuantityBoxes,
                l.Status,
                l.Remarks,
                // One row per real PulloutPick, never merged: "Confirm pick" always acts on exactly
                // one PickId, so the quantity shown here must always be that same record's own
                // QuantityBoxes - merging two picks that land at the same location/PKM into one
                // summed row let the picker edit a quantity that didn't match what Confirm actually
                // touched, and left the merged row stuck showing "To pick" whenever only the first
                // underlying pick got confirmed.
                l.Picks
                    .OrderBy(p => p.MfgMonth)
                    .ThenBy(p => p.PalletPosition.LocationCode)
                    .Select(p => new PulloutPickDto(
                        p.PalletPosition.LocationCode,
                        MfgMonthParser.Format(p.MfgMonth),
                        p.QuantityBoxes,
                        p.OverrideReason,
                        p.Id,
                        p.PalletPositionId,
                        p.PalletPosition.IsVirtual,
                        p.PickedAt,
                        p.PickedQuantityBoxes,
                        p.MoveToPalletPositionId,
                        p.MoveToPalletPosition != null ? p.MoveToPalletPosition.LocationCode : null,
                        p.MoveQuantityBoxes,
                        TakeOnVehicle(l.MaterialId, p.MfgMonth, p.PalletPositionId, p.QuantityBoxes),
                        p.MoveAppliedAt != null))
                    .ToList(),
                l.PlantName,
                l.Priority))
            .ToList();

        var headerFields = new PulloutLoadingSheetFieldsDto(
            transaction.TransportName, transaction.VehicleNumber, transaction.GateNumber, transaction.DriverNumber,
            transaction.PlanTime, transaction.DateText, transaction.StartTime, transaction.EndTime,
            transaction.WeightText, transaction.VolumeText);

        var pickingConfirmed = transaction.IsConfirmed && (transaction.ConfirmedAt != null || transaction.UploadHash == null);
        var canRefreshPick = false;
        if (transaction.IsConfirmed && !transaction.IsRejected && transaction.ConfirmedAt == null && transaction.UploadHash != null)
        {
            canRefreshPick = transaction.Lines.Any(l => l.PickedQuantityBoxes < l.RequestedQuantityBoxes)
                || transaction.Lines.Any(l => l.Picks.Any(RefreshPulloutPicksHandler.IsRechoosable)) // unsubmitted picks can be re-chosen
                || (await RefreshPulloutPicksHandler.FindInvalidAsync(db, transaction.ReferenceNumber, cancellationToken)).Count > 0;
        }

        return new PulloutDetailDto(transaction.Id, transaction.ReferenceNumber, transaction.CreatedAt, lines, transaction.IsConfirmed,
            transaction.IsRejected, transaction.RejectedAt, transaction.RejectedByUserName, transaction.RejectionReason,
            headerFields, warehouseAddress, pickingConfirmed, transaction.ConfirmedAt, transaction.ConfirmedByUserName, canRefreshPick)
        {
            IsPending = transaction.Status == Domain.Enums.OrderStatus.Draft,
            InitiatedAt = transaction.InitiatedAt,
            InitiatedByUserName = transaction.InitiatedByUserName
        };
    }

    private static IReadOnlyList<PulloutPickDto> MergePicks(IEnumerable<PulloutPickDto> picks) =>
        picks
            .GroupBy(pick => new
            {
                Location = pick.LocationCode.ToUpperInvariant(),
                Pkm = pick.MfgMonthLabel.ToUpperInvariant()
            })
            .Select(group => new PulloutPickDto(
                group.First().LocationCode,
                group.First().MfgMonthLabel,
                group.Sum(pick => pick.QuantityBoxes),
                group.Select(pick => pick.OverrideReason).FirstOrDefault(reason => !string.IsNullOrWhiteSpace(reason)),
                group.First().PickId,
                group.First().PalletPositionId,
                group.First().IsVirtual,
                group.All(pick => pick.PickedAt is not null) ? group.First().PickedAt : null,
                group.All(pick => pick.PickedQuantityBoxes is not null) ? group.Sum(pick => pick.PickedQuantityBoxes) : null,
                group.First().MoveToPalletPositionId,
                group.First().MoveToLocationCode,
                group.First().MoveQuantityBoxes,
                MoveApplied: group.First().MoveApplied))
            .OrderBy(pick => pick.MfgMonthLabel)
            .ThenBy(pick => pick.LocationCode)
            .ToList();
}
