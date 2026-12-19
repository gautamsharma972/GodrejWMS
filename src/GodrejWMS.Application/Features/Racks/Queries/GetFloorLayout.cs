using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Racks.Queries;

public sealed record FloorAreaOptionDto(int RackId, string Code, string Name, int Locations);

/// <summary>One material + PKM standing in a floor location (stock, an open reservation, or boxes waiting to be picked).</summary>
public sealed record FloorItemDto(long MaterialNumber, string MaterialDescription, string Pkm, decimal Boxes, int PalletSize, string Kind);

/// <summary>One pallet slot of a floor location; <see cref="ColorIndex"/> is the same for every pallet of one material on the map.</summary>
public sealed record FloorPalletDto(long MaterialNumber, string MaterialDescription, string Pkms, decimal Boxes, int PalletSize, int ColorIndex, bool HasWaitingPick);

public sealed record FloorLocationDto(
    int Id, string LocationCode, string? FlatLabel, int RackId, string RackCode, int Column, int ZoneTypeId, int MaxPallets, int PalletsUsed,
    decimal Boxes, decimal FillPercent, bool IsActive, IReadOnlyList<FloorPalletDto> Pallets, IReadOnlyList<FloorItemDto> Items,
    IReadOnlyList<string> GitInReferences, IReadOnlyList<string> GitOutReferences)
{
    public int PalletsFree => Math.Max(0, MaxPallets - PalletsUsed);

    /// <summary>empty, partial, full or inactive - the same states (and colours) as the rack map.</summary>
    public string State => !IsActive ? "inactive" : PalletsUsed == 0 && Boxes <= 0 ? "empty" : PalletsUsed >= MaxPallets ? "full" : "partial";
}

public sealed record FloorZoneDto(int ZoneTypeId, string Code, string Name, int SortOrder, IReadOnlyList<FloorLocationDto> Locations)
{
    public int PalletsUsed => Locations.Where(l => l.IsActive).Sum(l => Math.Min(l.PalletsUsed, l.MaxPallets));

    public int PalletsTotal => Locations.Where(l => l.IsActive).Sum(l => l.MaxPallets);

    public decimal FillPercent => PalletsTotal > 0 ? 100m * PalletsUsed / PalletsTotal : 0m;
}

public sealed record FloorLayoutDto(int WarehouseId, IReadOnlyList<FloorAreaOptionDto> Areas, IReadOnlyList<FloorZoneDto> Zones);

/// <summary>
/// The warehouse's floor locations (every location whose type holds mixed materials; virtual and GIT locations excluded), grouped by
/// each location's own zone in the zone master's order. Pallets used and free come from <see cref="LocationFill"/>, so the map always
/// matches what put-away counts. Zones with no floor locations are left out.
/// </summary>
public sealed record GetFloorLayoutQuery(int WarehouseId) : IRequest<FloorLayoutDto>;

public sealed class GetFloorLayoutHandler(IApplicationDbContext db, IWarehouseAccessService access) : IRequestHandler<GetFloorLayoutQuery, FloorLayoutDto>
{
    public async Task<FloorLayoutDto> Handle(GetFloorLayoutQuery request, CancellationToken cancellationToken)
    {
        if (!await access.HasAccessAsync(request.WarehouseId, cancellationToken))
        {
            throw new UnauthorizedAccessException("This warehouse is not assigned to you.");
        }

        var fill = await LocationFill.LoadAsync(db, request.WarehouseId, cancellationToken);
        var positions = (await db.PalletPositions.AsNoTracking()
                .Include(p => p.Rack)
                .Where(p => p.Rack.WarehouseId == request.WarehouseId && !p.IsVirtual)
                .ToListAsync(cancellationToken))
            .Where(p => !StorageRules.IsSystemLocation(p) && fill.Rules.IsMixed(p))
            .ToList();
        var zones = await db.ZoneTypes.AsNoTracking().IgnoreQueryFilters()
            .Select(z => new { z.Id, z.Code, z.DisplayName, z.SortOrder })
            .ToDictionaryAsync(z => z.Id, cancellationToken);

        // One colour per material across the whole map, so the same SKU looks the same in every location.
        var colors = new Dictionary<long, int>();
        int ColorOf(long materialNumber)
        {
            if (!colors.TryGetValue(materialNumber, out var index))
            {
                index = colors.Count % 12;
                colors[materialNumber] = index;
            }

            return index;
        }

        var locations = positions
            .OrderBy(p => p.Rack.Code, StringComparer.Ordinal).ThenBy(p => p.Column).ThenBy(p => p.Level)
            .Select(p =>
            {
                var f = fill.FillOf(p);
                var pallets = fill.PalletsOf(p)
                    .Select(x => new FloorPalletDto(x.MaterialNumber, x.MaterialDescription, x.Pkms, x.Boxes, x.PalletSize, ColorOf(x.MaterialNumber), x.HasWaitingPick))
                    .ToList();
                var items = fill.ItemsAt(p.Id)
                    .OrderBy(i => i.MaterialNumber).ThenBy(i => i.MfgMonth).ThenBy(i => i.Kind)
                    .Select(i => new FloorItemDto(i.MaterialNumber, i.MaterialDescription, MfgMonthParser.FormatOrNoPkm(i.MfgMonth), i.Boxes,
                        fill.Rules.PalletSize(i.MaterialId, p), KindText(i.Kind)))
                    .ToList();
                return new FloorLocationDto(p.Id, p.LocationCode, p.FlatLabel, p.RackId, p.Rack.Code, p.Column, p.ZoneTypeId, p.MaxPallets,
                    f.PalletsUsed, f.Boxes, f.FillPercent, p.IsActive, pallets, items,
                    fill.GitInReferences.GetValueOrDefault(p.Id) ?? [], fill.GitOutReferences.GetValueOrDefault(p.Id) ?? []);
            })
            .ToList();

        var zoneDtos = locations.GroupBy(l => l.ZoneTypeId)
            .Select(g =>
            {
                var zone = zones.GetValueOrDefault(g.Key);
                return new FloorZoneDto(g.Key, zone?.Code ?? "-", zone?.DisplayName ?? "No zone", zone?.SortOrder ?? int.MaxValue, g.ToList());
            })
            .OrderBy(z => z.SortOrder).ThenBy(z => z.Name)
            .ToList();
        // Grouped by id: the locations are loaded without tracking, so each one carries its own copy of its rack.
        var areas = positions.GroupBy(p => p.RackId)
            .Select(g => (Rack: g.First().Rack, Count: g.Count()))
            .Select(x => new FloorAreaOptionDto(x.Rack.Id, x.Rack.Code, string.IsNullOrWhiteSpace(x.Rack.Name) ? x.Rack.Code : x.Rack.Name, x.Count))
            .OrderBy(a => a.Code, StringComparer.Ordinal)
            .ToList();
        return new FloorLayoutDto(request.WarehouseId, areas, zoneDtos);
    }

    private static string KindText(LocationItemKind kind) => kind switch
    {
        LocationItemKind.Reserved => "Reserved",
        LocationItemKind.WaitingPick => "GIT-OUT",
        _ => "Stock"
    };
}
