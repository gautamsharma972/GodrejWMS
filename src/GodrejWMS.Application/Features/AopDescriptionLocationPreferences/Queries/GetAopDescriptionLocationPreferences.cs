using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.AopDescriptionLocationPreferences.Dtos;
using GodrejWMS.Application.Common;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.AopDescriptionLocationPreferences.Queries;

public sealed record GetAopDescriptionLocationPreferencesQuery : IRequest<IReadOnlyList<AopDescriptionLocationPreferenceDto>>;

public sealed class GetAopDescriptionLocationPreferencesHandler(IApplicationDbContext db)
    : IRequestHandler<GetAopDescriptionLocationPreferencesQuery, IReadOnlyList<AopDescriptionLocationPreferenceDto>>
{
    public async Task<IReadOnlyList<AopDescriptionLocationPreferenceDto>> Handle(
        GetAopDescriptionLocationPreferencesQuery request, CancellationToken cancellationToken)
    {
        var rows = await db.AopDescriptionLocationPreferences.AsNoTracking()
            .OrderBy(x => x.AopDescription.Code)
            .ThenBy(x => x.Priority)
            .ThenBy(x => x.FromPalletPosition.Rack.Warehouse.Code)
            .ThenBy(x => x.FromPalletPosition.Rack.Code)
            .ThenBy(x => x.FromPalletPosition.Column)
            .ThenBy(x => x.FromPalletPosition.Level)
            .Select(x => new AopDescriptionLocationPreferenceDto(
                x.Id,
                x.AopDescriptionId,
                x.AopDescription.Code,
                x.AopDescription.Description,
                x.FromPalletPosition.Rack.WarehouseId,
                x.FromPalletPosition.Rack.Warehouse.Code,
                x.FromPalletPosition.RackId,
                x.FromPalletPosition.Rack.Code,
                x.FromPalletPositionId,
                x.FromPalletPosition.LocationCode,
                x.ToPalletPositionId,
                x.ToPalletPosition.LocationCode,
                x.IsActive,
                x.Priority,
                x.FromPalletPosition.LocationType.DisplayName,
                null))
            .ToListAsync(cancellationToken);

        // Rule warnings: compare each range with its AOP's storage rule, the same way put-away will.
        var facts = await db.AopDescriptionLocationPreferences.AsNoTracking()
            .Select(x => new
            {
                x.Id,
                x.AopDescription.StorageMode,
                x.AopDescription.MaxRackLevel,
                TypeId = x.FromPalletPosition.LocationTypeId,
                FromLevel = x.FromPalletPosition.Level,
                ToLevel = x.ToPalletPosition.Level
            })
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        return rows.Select(r =>
        {
            if (!facts.TryGetValue(r.Id, out var f)) return r;
            var isFloor = f.TypeId == LocationTypeIds.Floor;
            string? warning = f.StorageMode switch
            {
                StorageMode.FloorOnly when !isFloor => "The AOP is Floor only, so put-away will not use this rack range.",
                StorageMode.RackOnly when isFloor => "The AOP is Rack only, so put-away will not use this floor range.",
                _ => null
            };
            if (warning is null && f.MaxRackLevel is { } max && f.TypeId == LocationTypeIds.Rack && f.ToLevel > max)
            {
                warning = f.FromLevel > max
                    ? $"The AOP goes up to {StorageRules.LevelName(max)} only, so put-away will not use this range."
                    : $"The AOP goes up to {StorageRules.LevelName(max)} only; levels above it in this range will not be used.";
            }

            return warning is null ? r : r with { RuleWarning = warning };
        }).ToList();
    }
}

public sealed record GetAopLocationOptionsQuery : IRequest<IReadOnlyList<AopLocationOptionDto>>;

public sealed class GetAopLocationOptionsHandler(IApplicationDbContext db)
    : IRequestHandler<GetAopLocationOptionsQuery, IReadOnlyList<AopLocationOptionDto>>
{
    public async Task<IReadOnlyList<AopLocationOptionDto>> Handle(
        GetAopLocationOptionsQuery request, CancellationToken cancellationToken) =>
        await db.PalletPositions.AsNoTracking()
            .Where(x => x.IsActive && !x.IsVirtual && !x.Rack.IsSystem && x.Rack.IsActive && x.Rack.Warehouse.IsActive)
            .OrderBy(x => x.Rack.Warehouse.Code)
            .ThenBy(x => x.Rack.Code)
            .ThenBy(x => x.Column)
            .ThenBy(x => x.Level)
            .Select(x => new AopLocationOptionDto(
                x.Id,
                x.Rack.WarehouseId,
                x.Rack.Warehouse.Code,
                x.RackId,
                x.Rack.Code,
                x.Column,
                x.Level,
                x.LocationCode,
                x.LocationType.DisplayName))
            .ToListAsync(cancellationToken);
}
