using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Locations.Queries;

/// <summary>A rack code that has locations to print labels for.</summary>
public sealed record LocationLabelRackDto(string RackCode, string RackName, int Locations);

public sealed record LocationLabelDto(int PalletPositionId, int RackId, string RackCode, int Column, int Level, string LocationCode);

[RequiresPermission(PermissionKeys.Menu.ViewLocations)]
public sealed record GetLocationLabelRacksQuery(int WarehouseId) : IRequest<IReadOnlyList<LocationLabelRackDto>>;

/// <summary>The locations of one rack code in rack order (column, then level), optionally limited to the inclusive range
/// <paramref name="FromLocation"/> .. <paramref name="ToLocation"/>.</summary>
[RequiresPermission(PermissionKeys.Menu.ViewLocations)]
public sealed record GetLocationLabelsQuery(int WarehouseId, string RackCode, string? FromLocation = null, string? ToLocation = null)
    : IRequest<IReadOnlyList<LocationLabelDto>>;

internal static class LocationLabels
{
    /// <summary>Real, active locations only: overflow (virtual) locations have no place on the floor to stick a label on.</summary>
    public static async Task<IQueryable<Domain.Entities.PalletPosition>> PrintableAsync(
        IApplicationDbContext db, IWarehouseAccessService access, int warehouseId, CancellationToken cancellationToken)
    {
        if (!await access.HasAccessAsync(warehouseId, cancellationToken))
        {
            throw new UnauthorizedAccessException("Warehouse is not assigned to you.");
        }

        return db.PalletPositions.AsNoTracking()
            .Where(p => p.Rack.WarehouseId == warehouseId && !p.Rack.IsSystem && p.Rack.IsActive && p.IsActive && !p.IsVirtual);
    }
}

public sealed class GetLocationLabelRacksHandler(IApplicationDbContext db, IWarehouseAccessService access)
    : IRequestHandler<GetLocationLabelRacksQuery, IReadOnlyList<LocationLabelRackDto>>
{
    public async Task<IReadOnlyList<LocationLabelRackDto>> Handle(GetLocationLabelRacksQuery request, CancellationToken cancellationToken)
    {
        var positions = await LocationLabels.PrintableAsync(db, access, request.WarehouseId, cancellationToken);
        var racks = await positions
            .GroupBy(p => new { p.Rack.Code, p.Rack.Name })
            .Select(g => new { g.Key.Code, g.Key.Name, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return racks
            .OrderBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
            .Select(r => new LocationLabelRackDto(r.Code, string.IsNullOrWhiteSpace(r.Name) ? r.Code : r.Name, r.Count))
            .ToList();
    }
}

public sealed class GetLocationLabelsHandler(IApplicationDbContext db, IWarehouseAccessService access)
    : IRequestHandler<GetLocationLabelsQuery, IReadOnlyList<LocationLabelDto>>
{
    public async Task<IReadOnlyList<LocationLabelDto>> Handle(GetLocationLabelsQuery request, CancellationToken cancellationToken)
    {
        var positions = await LocationLabels.PrintableAsync(db, access, request.WarehouseId, cancellationToken);
        var code = request.RackCode.Trim().ToUpper();
        var all = await positions
            .Where(p => p.Rack.Code.ToUpper() == code)
            .OrderBy(p => p.Column).ThenBy(p => p.Level).ThenBy(p => p.LocationCode)
            .Select(p => new LocationLabelDto(p.Id, p.RackId, p.Rack.Code, p.Column, p.Level, p.LocationCode))
            .ToListAsync(cancellationToken);

        int IndexOf(string? location, int fallback)
        {
            if (string.IsNullOrWhiteSpace(location)) return fallback;
            var index = all.FindIndex(l => string.Equals(l.LocationCode, location.Trim(), StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : throw new InvalidOperationException($"{location.Trim()} is not a location of rack {request.RackCode}.");
        }

        if (all.Count == 0) return all;
        var from = IndexOf(request.FromLocation, 0);
        var to = IndexOf(request.ToLocation, all.Count - 1);
        if (from > to) throw new InvalidOperationException("From Location cannot be after To Location.");
        return all.GetRange(from, to - from + 1);
    }
}
