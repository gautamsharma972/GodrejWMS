using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Models;
using GodrejWMS.Application.Features.Racks.Dtos;
using GodrejWMS.Domain.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Locations.Queries;

public sealed record GetLocationsQuery(
    string? Search = null,
    int? LocationTypeId = null,
    int? LocationSubtypeId = null,
    int? ZoneTypeId = null,
    bool? IsActive = null,
    int? WarehouseId = null,
    string SortBy = "location",
    bool SortDescending = false,
    int PageNumber = 1,
    int PageSize = 50,
    bool? IsVirtual = null,
    string? VirtualStatus = null) : IRequest<PaginatedList<PalletPositionDto>>;

public sealed class GetLocationsHandler(IApplicationDbContext db)
    : IRequestHandler<GetLocationsQuery, PaginatedList<PalletPositionDto>>
{
    public async Task<PaginatedList<PalletPositionDto>> Handle(GetLocationsQuery request, CancellationToken cancellationToken)
    {
        var query = db.PalletPositions
            .AsNoTracking()
            .Where(p => request.WarehouseId == null || p.Rack.WarehouseId == request.WarehouseId)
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
                p.IsVirtual,
                p.VirtualStatus,
                RackCode = p.Rack.Code,
                OccupiedBoxes = p.StockBatches.Where(b => b.Material.IsActive).Sum(b => (decimal?)b.QuantityBoxes) ?? 0m,
                OccupyingPalletCapacityBoxes = p.StockBatches.Where(b => b.Material.IsActive)
                    .Where(b => b.QuantityBoxes > 0)
                    .Min(b => (int?)b.Material.PalletCapacityBoxes)
            });

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(p =>
                p.LocationCode.Contains(term) ||
                (p.FlatLabel != null && p.FlatLabel.Contains(term)) ||
                p.RackCode.Contains(term));
        }

        if (request.IsVirtual.HasValue)
        {
            query = query.Where(p => p.IsVirtual == request.IsVirtual.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.VirtualStatus))
        {
            query = query.Where(p => p.VirtualStatus == request.VirtualStatus);
        }

        if (request.LocationTypeId.HasValue)
        {
            query = query.Where(p => p.LocationTypeId == request.LocationTypeId.Value);
        }

        if (request.LocationSubtypeId.HasValue)
        {
            query = query.Where(p => p.LocationSubtypeId == request.LocationSubtypeId.Value);
        }

        if (request.ZoneTypeId.HasValue)
        {
            query = query.Where(p => p.ZoneTypeId == request.ZoneTypeId.Value);
        }

        if (request.IsActive.HasValue)
        {
            query = query.Where(p => p.IsActive == request.IsActive.Value);
        }

        query = (request.SortBy, request.SortDescending) switch
        {
            ("rack", false) => query.OrderBy(p => p.RackCode).ThenBy(p => p.Column).ThenBy(p => p.Level),
            ("rack", true) => query.OrderByDescending(p => p.RackCode).ThenBy(p => p.Column).ThenBy(p => p.Level),
            ("level", false) => query.OrderBy(p => p.Level).ThenBy(p => p.LocationCode),
            ("level", true) => query.OrderByDescending(p => p.Level).ThenBy(p => p.LocationCode),
            ("column", false) => query.OrderBy(p => p.Column).ThenBy(p => p.LocationCode),
            ("column", true) => query.OrderByDescending(p => p.Column).ThenBy(p => p.LocationCode),
            ("type", false) => query.OrderBy(p => p.LocationTypeName).ThenBy(p => p.LocationCode),
            ("type", true) => query.OrderByDescending(p => p.LocationTypeName).ThenBy(p => p.LocationCode),
            ("subtype", false) => query.OrderBy(p => p.LocationSubtypeName).ThenBy(p => p.LocationCode),
            ("subtype", true) => query.OrderByDescending(p => p.LocationSubtypeName).ThenBy(p => p.LocationCode),
            ("zone", false) => query.OrderBy(p => p.ZoneTypeName).ThenBy(p => p.LocationCode),
            ("zone", true) => query.OrderByDescending(p => p.ZoneTypeName).ThenBy(p => p.LocationCode),
            ("distance", false) => query.OrderBy(p => p.DistancePriority).ThenBy(p => p.LocationCode),
            ("distance", true) => query.OrderByDescending(p => p.DistancePriority).ThenBy(p => p.LocationCode),
            ("occupancy", false) => query.OrderBy(p => p.OccupiedBoxes).ThenBy(p => p.LocationCode),
            ("occupancy", true) => query.OrderByDescending(p => p.OccupiedBoxes).ThenBy(p => p.LocationCode),
            ("active", false) => query.OrderBy(p => p.IsActive).ThenBy(p => p.LocationCode),
            ("active", true) => query.OrderByDescending(p => p.IsActive).ThenBy(p => p.LocationCode),
            (_, true) => query.OrderByDescending(p => p.LocationCode),
            _ => query.OrderBy(p => p.LocationCode)
        };

        var totalCount = await query.CountAsync(cancellationToken);
        var page = await query
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        // Floor (mixed-material) locations on this page count pallets per material (see LocationFill).
        var floorFills = await LocationFill.FloorFillsAsync(db, null, cancellationToken, page.Select(p => p.Id).ToList());

        var rows = page
            .Select(p =>
            {
                var capacityBoxes = p.OccupyingPalletCapacityBoxes is { } palletCapacity
                    ? (int?)PalletCapacityCalculator.EffectiveCapacityBoxes(p.MaxPallets, palletCapacity)
                    : null;
                var occupiedBoxes = p.OccupiedBoxes;
                var isFull = capacityBoxes is { } capForFull && occupiedBoxes >= capForFull;
                if (floorFills.TryGetValue(p.Id, out var floor))
                {
                    capacityBoxes = floor.CapacityBoxes is { } floorCapacity ? (int)floorCapacity : null;
                    occupiedBoxes = floor.Boxes;
                    isFull = floor.IsFull;
                }

                return new PalletPositionDto(
                    p.Id,
                    p.RackId,
                    p.LocationCode,
                    p.FlatLabel,
                    p.Column,
                    p.Level,
                    p.LocationTypeId,
                    p.LocationTypeCode,
                    p.LocationTypeName,
                    p.LocationSubtypeId,
                    p.LocationSubtypeCode,
                    p.LocationSubtypeName,
                    p.ZoneTypeId,
                    p.ZoneTypeCode,
                    p.ZoneTypeName,
                    p.DistancePriority,
                    p.MaxPallets,
                    capacityBoxes,
                    occupiedBoxes,
                    capacityBoxes is { } cap ? cap - occupiedBoxes : null,
                    isFull,
                    p.IsActive,
                    Array.Empty<PalletPositionStockDto>(),
                    null,
                    p.IsVirtual,
                    p.VirtualStatus);
            })
            .ToList();

        return new PaginatedList<PalletPositionDto>(rows, totalCount, request.PageNumber, request.PageSize);
    }
}
