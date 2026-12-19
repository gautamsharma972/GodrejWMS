using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Racks.Dtos;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Racks.Queries;

/// <summary>Returns a rack's full pallet-position grid with live occupancy, for the rack layout visualization.</summary>
public sealed record GetRackLayoutQuery(int RackId) : IRequest<RackLayoutDto>;

public sealed class GetRackLayoutHandler(IApplicationDbContext db) : IRequestHandler<GetRackLayoutQuery, RackLayoutDto>
{
    public async Task<RackLayoutDto> Handle(GetRackLayoutQuery request, CancellationToken cancellationToken)
    {
        var rack = await db.Racks.AsNoTracking().FirstOrDefaultAsync(r => r.Id == request.RackId, cancellationToken)
            ?? throw new NotFoundException(nameof(Rack), request.RackId);

        var positions = await db.PalletPositions
            .AsNoTracking()
            .Where(p => p.RackId == request.RackId)
            .Select(p => new
            {
                p.Id,
                p.LocationCode,
                p.FlatLabel,
                p.Column,
                p.Level,
                p.LocationTypeId,
                LocationTypeCode = p.LocationType.Code,
                LocationTypeName = p.LocationType.DisplayName,
                p.LocationSubtypeId,
                LocationSubtypeCode = p.LocationSubtype.Code,
                LocationSubtypeName = p.LocationSubtype.DisplayName,
                p.ZoneTypeId,
                ZoneTypeCode = p.ZoneType.Code,
                ZoneTypeName = p.ZoneType.DisplayName,
                p.DistancePriority,
                p.MaxPallets,
                p.IsActive,
                StockBoxes = p.StockBatches.Where(b => b.Material.IsActive).Sum(b => (decimal?)b.QuantityBoxes) ?? 0m,
                OccupyingPalletCapacityBoxes = p.StockBatches.Where(b => b.Material.IsActive)
                    .Where(b => b.QuantityBoxes > 0)
                    .Min(b => (int?)b.Material.PalletCapacityBoxes),
                Stock = p.StockBatches.Where(b => b.Material.IsActive)
                    .Where(b => b.QuantityBoxes > 0)
                    .OrderBy(b => b.Material.MaterialNumber)
                    .ThenBy(b => b.MfgMonth)
                    .Select(b => new
                    {
                        b.Material.MaterialNumber,
                        MaterialDescription = b.Material.Description,
                        b.Material.DesignType,
                        b.MfgMonth,
                        StockSubtypeCode = b.StockSubtype.Code,
                        StockSubtypeName = b.StockSubtype.DisplayName,
                        b.QuantityBoxes
                    })
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        var reservations = await db.InwardPutaways.AsNoTracking()
            .Where(ip => !ip.IsConfirmed && ip.PalletPosition.RackId == request.RackId)
            .OrderBy(ip => ip.InwardTransactionLine.InwardTransaction.ReferenceNumber)
            .Select(ip => new
            {
                ip.PalletPositionId,
                ip.InwardTransactionLine.InwardTransaction.ReferenceNumber,
                ip.InwardTransactionLine.Material.MaterialNumber,
                MaterialDescription = ip.InwardTransactionLine.Material.Description,
                ip.InwardTransactionLine.Material.PalletCapacityBoxes,
                ip.InwardTransactionLine.MfgMonth,
                ip.QuantityBoxes
            }).ToListAsync(cancellationToken);

        // Grouped once up front instead of re-scanning the whole reservations list per position
        // (an O(positions x reservations) linear scan inside the Select below otherwise).
        var reservationsByPosition = reservations.ToLookup(r => r.PalletPositionId);

        // Floor (mixed-material) locations: pallets counted per material, boxes waiting to be picked included (see LocationFill).
        var floorFills = await LocationFill.FloorFillsAsync(db, null, cancellationToken, positions.Select(p => p.Id).ToList());

        var dtoPositions = positions
            .OrderBy(p => p.Level).ThenBy(p => p.Column)
            .Select(p =>
            {
                var positionReservations = reservationsByPosition[p.Id].ToList();
                var palletCapacity = p.OccupyingPalletCapacityBoxes
                    ?? positionReservations.Select(r => (int?)r.PalletCapacityBoxes).FirstOrDefault();
                var capacityBoxes = palletCapacity is { } capacityPerPallet
                    ? (int?)PalletCapacityCalculator.EffectiveCapacityBoxes(p.MaxPallets, capacityPerPallet)
                    : null;
                var reservedBoxes = positionReservations.Sum(r => r.QuantityBoxes);
                var committedBoxes = p.StockBoxes + reservedBoxes;
                var isFull = capacityBoxes is { } capForFull && committedBoxes >= capForFull;
                if (floorFills.TryGetValue(p.Id, out var floor))
                {
                    capacityBoxes = floor.CapacityBoxes is { } floorCapacity ? (int)floorCapacity : null;
                    committedBoxes = floor.Boxes;
                    isFull = floor.IsFull;
                }

                return new PalletPositionDto(
                    p.Id, rack.Id, p.LocationCode, p.FlatLabel, p.Column, p.Level,
                    p.LocationTypeId, p.LocationTypeCode, p.LocationTypeName, p.LocationSubtypeId, p.LocationSubtypeCode, p.LocationSubtypeName, p.ZoneTypeId, p.ZoneTypeCode, p.ZoneTypeName, p.DistancePriority, p.MaxPallets, capacityBoxes,
                    committedBoxes, capacityBoxes is { } cap ? Math.Max(0, cap - committedBoxes) : null, isFull, p.IsActive,
                    p.Stock.Select(s => new PalletPositionStockDto(
                        s.MaterialNumber,
                        s.MaterialDescription,
                        s.DesignType,
                        MfgMonthParser.Format(s.MfgMonth),
                        s.StockSubtypeCode,
                        s.StockSubtypeName,
                        s.QuantityBoxes)).ToList(),
                    positionReservations.Select(r => new PalletPositionReservationDto(
                        r.ReferenceNumber, r.MaterialNumber, r.MaterialDescription,
                        MfgMonthParser.FormatOrNoPkm(r.MfgMonth), r.QuantityBoxes)).ToList());
            })
            .ToList();

        return new RackLayoutDto(rack.Id, rack.Code, rack.Columns, rack.Levels, dtoPositions);
    }
}
