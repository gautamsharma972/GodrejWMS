using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward.Dtos;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Services;
using GodrejWMS.Application.Features.StockMaster;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Inward.Queries;

/// <summary>
/// Lists active pallet positions the operator can re-route a pending (unconfirmed) put-away
/// reservation to, with enough free capacity to hold it. The position currently holding the
/// reservation is always included and flagged <see cref="InwardPalletChangeOptionDto.IsCurrent"/>.
/// </summary>
public sealed record GetInwardPalletChangeOptionsQuery(int PutawayId) : IRequest<IReadOnlyList<InwardPalletChangeOptionDto>>;

public sealed class GetInwardPalletChangeOptionsHandler(IApplicationDbContext db, IPermissionService? permissions = null)
    : IRequestHandler<GetInwardPalletChangeOptionsQuery, IReadOnlyList<InwardPalletChangeOptionDto>>
{
    public async Task<IReadOnlyList<InwardPalletChangeOptionDto>> Handle(
        GetInwardPalletChangeOptionsQuery request, CancellationToken cancellationToken)
    {
        var putaway = await db.InwardPutaways
            .AsNoTracking()
            .Include(p => p.InwardTransactionLine)
            .Include(p => p.PalletPosition)
            .FirstOrDefaultAsync(p => p.Id == request.PutawayId, cancellationToken)
            ?? throw new NotFoundException(nameof(InwardPutaway), request.PutawayId);

        if (putaway.IsConfirmed)
        {
            throw new InvalidOperationException("This put-away has already been confirmed and can no longer be changed.");
        }

        var material = await db.Materials
            .AsNoTracking()
            .FirstAsync(m => m.Id == putaway.InwardTransactionLine.MaterialId, cancellationToken);
        // Every OTHER unconfirmed reservation counts as occupied; this putaway's own current
        // reservation is excluded so a location can show its true free capacity once this
        // quantity is moved off it.
        var reservations = await db.InwardPutaways
            .AsNoTracking()
            .Where(p => !p.IsConfirmed && p.Id != putaway.Id)
            .Select(p => new
            {
                p.PalletPositionId, p.InwardTransactionLine.MaterialId, p.InwardTransactionLine.MfgMonth, p.QuantityBoxes,
                p.InwardTransactionLine.Material.IsActive
            })
            .ToListAsync(cancellationToken);
        var batches = await db.StockBatches
            .AsNoTracking()
            .Where(b => b.QuantityBoxes > 0 && b.Material.IsActive)
            .Select(b => new { b.PalletPositionId, b.MaterialId, b.MfgMonth, b.QuantityBoxes })
            .ToListAsync(cancellationToken);

        var positions = await db.PalletPositions
            .AsNoTracking()
            .Include(p => p.LocationSubtype)
            .Include(p => p.ZoneType)
            .Where(p => p.IsActive && !p.IsVirtual)
            .ToListAsync(cancellationToken);

        var pickPending = await StockFlowStatus.PickPendingPositionsAsync(db, null, cancellationToken);
        var rules = await StorageRules.LoadAsync(db, [material.Id], cancellationToken);
        var waiting = await StorageGuard.WaitingPicksAsync(db, rules, positions, cancellationToken);

        // Capacity counts every reservation; the material / PKM mixing rule (the same one the engine and the manual-reroute command
        // enforce) ignores deactivated materials, which no longer occupy their location.
        var contents = batches.Select(b => (b.PalletPositionId, Content: new LocationContent(b.MaterialId, b.MfgMonth, b.QuantityBoxes), Active: true))
            .Concat(reservations.Select(r => (r.PalletPositionId, Content: new LocationContent(r.MaterialId, r.MfgMonth, r.QuantityBoxes), Active: r.IsActive)))
            .Concat(waiting.SelectMany(w => w.Value.Select(c => (PalletPositionId: w.Key, Content: c, Active: true))))
            .GroupBy(x => x.PalletPositionId)
            .ToDictionary(g => g.Key, g => g.ToList());
        await StorageGuard.LoadContentMaterialsAsync(db, rules, contents.Values.SelectMany(c => c.Select(x => x.Content)), cancellationToken);

        // A location the material's storage rule forbids (floor only, rack only, highest level) is offered only to a supervisor.
        var canOverride = await GroundFloorRule.CanOverrideAsync(permissions, cancellationToken);
        var typeNames = await db.LocationTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.DisplayName, cancellationToken);

        var options = positions
            .Select(p =>
            {
                var here = contents.TryGetValue(p.Id, out var found) ? found : [];
                var all = here.Select(x => x.Content).ToList();
                var occupied = all.Where(c => c.Boxes > 0).Sum(c => c.Boxes);
                var effectiveCapacity = PalletCapacityCalculator.EffectiveCapacityBoxes(p.MaxPallets, rules.PalletSize(material.Id, p));
                var free = Math.Max(0, StorageGuard.SpareBoxes(rules, p, material.Id, all));
                var isCurrent = p.Id == putaway.PalletPositionId;
                var compatible = StorageGuard.MixingProblem(rules, p, material.Id, putaway.InwardTransactionLine.MfgMonth,
                        here.Where(x => x.Active).Select(x => x.Content)) is null
                    && (canOverride || rules.Restriction(material.Id, p) is null);

                return (Compatible: compatible, Dto: new InwardPalletChangeOptionDto(
                    p.Id, p.LocationCode, p.LocationSubtypeId, p.LocationSubtype.Code, p.LocationSubtype.DisplayName,
                    p.ZoneTypeId, p.ZoneType.Code, p.ZoneType.DisplayName, p.DistancePriority,
                    (int)effectiveCapacity, occupied, free, isCurrent, pickPending.ContainsKey(p.Id),
                    typeNames.GetValueOrDefault(p.LocationTypeId, ""), p.MaxPallets,
                    rules.IsMixed(p) ? rules.PalletsUsed(p, all.Where(c => c.Boxes > 0).Select(c => (c.MaterialId, c.Boxes))) : null));
            })
            .Where(o => o.Dto.IsCurrent || (o.Compatible && o.Dto.LocationSubtypeId == putaway.PalletPosition.LocationSubtypeId && o.Dto.FreeBoxes > 0
                && (!material.RequirePreferredZone || !material.PreferredZoneTypeId.HasValue || o.Dto.ZoneTypeId == material.PreferredZoneTypeId.Value)))
            .Select(o => o.Dto)
            .OrderByDescending(o => o.IsCurrent)
            .ThenBy(o => o.DistancePriority)
            .ThenBy(o => o.LocationCode)
            .ToList();

        return options;
    }
}
