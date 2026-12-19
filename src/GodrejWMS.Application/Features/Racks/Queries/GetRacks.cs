using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Racks.Dtos;
using GodrejWMS.Domain.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Racks.Queries;

public sealed record GetRacksQuery(int? WarehouseId = null) : IRequest<IReadOnlyList<RackDto>>;

public sealed class GetRacksHandler(IApplicationDbContext db) : IRequestHandler<GetRacksQuery, IReadOnlyList<RackDto>>
{
    public async Task<IReadOnlyList<RackDto>> Handle(GetRacksQuery request, CancellationToken cancellationToken)
    {
        // Two flat queries instead of one correlated subquery per pallet position (the previous
        // shape: for every position, a nested filtered/ordered lookup into StockBatches joined to
        // Material) - that pattern is what made this page slow to load as rack/position counts
        // grew, since the database had to evaluate one correlated subquery per position with no
        // index led by PalletPositionId to seek on. A single GROUP BY over StockBatches (which can
        // use such an index) gives the same per-position occupancy/capacity data in one pass.
        var racks = await db.Racks
            .AsNoTracking()
            // The hidden per-warehouse overflow rack that owns the virtual locations is not a real rack.
            .Where(r => !r.IsSystem && (request.WarehouseId == null || r.WarehouseId == request.WarehouseId))
            .OrderBy(r => r.Code)
            .Select(r => new
            {
                r.Id,
                r.Code,
                r.Name,
                r.Columns,
                r.FromColumn,
                r.Levels,
                r.ShelfLengthMm,
                r.ShelfWidthMm,
                r.ShelfHeightMm,
                r.IsActive,
                r.MapRow,
                r.MapOrder,
                r.WarehouseId,
                Positions = r.PalletPositions.Select(p => new { p.Id, p.MaxPallets, p.LocationTypeId, p.Level, p.Column, p.IsActive }).ToList()
            })
            .ToListAsync(cancellationToken);

        var typeNames = await db.LocationTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.DisplayName, cancellationToken);

        var positionIds = racks.SelectMany(r => r.Positions).Select(p => p.Id).ToList();

        // Capacity is driven by the material(s) occupying a position (the smallest Pallet Size when it
        // holds several) - an empty position has no material context, so it
        // contributes nothing to the rack's total capacity.
        var stockByPosition = await db.StockBatches
            .AsNoTracking()
            .Where(b => b.QuantityBoxes > 0 && b.Material.IsActive && positionIds.Contains(b.PalletPositionId))
            .GroupBy(b => b.PalletPositionId)
            .Select(g => new { PalletPositionId = g.Key, PalletCapacityBoxes = g.Min(b => b.Material.PalletCapacityBoxes) })
            .ToDictionaryAsync(x => x.PalletPositionId, x => x.PalletCapacityBoxes, cancellationToken);

        // Floor (mixed-material) locations count pallets per material instead (see LocationFill).
        var floorFills = await LocationFill.FloorFillsAsync(db, request.WarehouseId, cancellationToken);

        return racks
            .Select(r =>
            {
                var totalPositions = r.Positions.Count;
                var occupiedPositions = r.Positions.Count(p => stockByPosition.ContainsKey(p.Id));
                var totalCapacityBoxes = (int)r.Positions.Sum(p =>
                    floorFills.TryGetValue(p.Id, out var floor) ? floor.CapacityBoxes ?? 0
                    : stockByPosition.TryGetValue(p.Id, out var cap) ? PalletCapacityCalculator.EffectiveCapacityBoxes(p.MaxPallets, cap) : 0);

                // The type the rack was generated with: its first location (all locations share it unless edited one by one).
                var typeId = r.Positions.OrderBy(p => p.Level).ThenBy(p => p.Column).Select(p => (int?)p.LocationTypeId).FirstOrDefault()
                    ?? GodrejWMS.Domain.Entities.LocationTypeIds.Rack;

                return new RackDto(
                    r.Id, r.Code, r.Name, r.Columns, r.FromColumn, r.FromColumn + r.Columns - 1, r.Levels,
                    r.ShelfLengthMm, r.ShelfWidthMm, r.ShelfHeightMm,
                    r.IsActive, totalPositions, totalCapacityBoxes, occupiedPositions,
                    totalPositions == 0 ? 0 : Math.Round(100m * occupiedPositions / totalPositions, 1),
                    typeId, typeNames.GetValueOrDefault(typeId, "Rack"),
                    r.Positions.Where(p => p.IsActive).Sum(p => p.MaxPallets),
                    r.MapRow, r.MapOrder, r.WarehouseId);
            })
            .ToList();
    }
}
