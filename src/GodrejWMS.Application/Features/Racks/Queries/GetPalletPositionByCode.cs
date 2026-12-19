using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Racks.Dtos;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Racks.Queries;

public sealed record GetPalletPositionByCodeQuery(string LocationCode) : IRequest<PalletPositionDto>;

public sealed class GetPalletPositionByCodeHandler(IApplicationDbContext db)
    : IRequestHandler<GetPalletPositionByCodeQuery, PalletPositionDto>
{
    public async Task<PalletPositionDto> Handle(GetPalletPositionByCodeQuery request, CancellationToken cancellationToken)
    {
        var locationCode = request.LocationCode.Trim();
        var position = await db.PalletPositions
            .AsNoTracking()
            .Where(p => p.LocationCode == locationCode)
            .Select(p => new
            {
                p.Id,
                p.RackId,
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
                OccupiedBoxes = p.StockBatches.Where(b => b.Material.IsActive).Sum(b => (decimal?)b.QuantityBoxes) ?? 0m,
                // A position normally holds one material; one holding several (left-over stock) is only as
                // roomy as the smallest Pallet Size among them.
                OccupyingPalletCapacityBoxes = p.StockBatches.Where(b => b.Material.IsActive)
                    .Where(b => b.QuantityBoxes > 0)
                    .Min(b => (int?)b.Material.PalletCapacityBoxes),
                Stock = p.StockBatches.Where(b => b.Material.IsActive)
                    .Where(b => b.QuantityBoxes > 0)
                    .OrderBy(b => b.Material.MaterialNumber)
                    .ThenBy(b => b.MfgMonth)
                    .Select(b => new
                    {
                        b.MaterialId,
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
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException(nameof(PalletPosition), locationCode);

        var capacityBoxes = position.OccupyingPalletCapacityBoxes is { } palletCapacity
            ? (int?)PalletCapacityCalculator.EffectiveCapacityBoxes(position.MaxPallets, palletCapacity)
            : null;
        var occupiedBoxes = position.OccupiedBoxes;
        var isFull = capacityBoxes is { } capForFull && occupiedBoxes >= capForFull;
        int? palletsUsed = null;
        // A floor (mixed-material) location counts pallets per material, boxes waiting to be picked included (see LocationFill).
        if ((await LocationFill.FloorFillsAsync(db, null, cancellationToken, [position.Id])).TryGetValue(position.Id, out var floor))
        {
            capacityBoxes = floor.CapacityBoxes is { } floorCapacity ? (int)floorCapacity : null;
            occupiedBoxes = floor.Boxes;
            isFull = floor.IsFull;
            palletsUsed = floor.PalletsUsed;
        }

        return new PalletPositionDto(
            position.Id,
            position.RackId,
            position.LocationCode,
            position.FlatLabel,
            position.Column,
            position.Level,
            position.LocationTypeId,
            position.LocationTypeCode,
            position.LocationTypeName,
            position.LocationSubtypeId,
            position.LocationSubtypeCode,
            position.LocationSubtypeName,
            position.ZoneTypeId,
            position.ZoneTypeCode,
            position.ZoneTypeName,
            position.DistancePriority,
            position.MaxPallets,
            capacityBoxes,
            occupiedBoxes,
            capacityBoxes is { } cap ? Math.Max(0, cap - occupiedBoxes) : null,
            isFull,
            position.IsActive,
            position.Stock.Select(s => new PalletPositionStockDto(
                s.MaterialNumber,
                s.MaterialDescription,
                s.DesignType,
                MfgMonthParser.Format(s.MfgMonth),
                s.StockSubtypeCode,
                s.StockSubtypeName,
                s.QuantityBoxes,
                s.MaterialId,
                s.MfgMonth)).ToList(),
            PalletsUsed: palletsUsed);
    }
}
