using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout.Queries;

public sealed record RelocationSuggestionDto(
    int PalletPositionId,
    string LocationCode,
    int Level,
    bool IsVirtual,
    decimal SpareBoxes,
    string Reason,
    // Shown by the mobile app ("Floor · 1 of 3 pallets free"); optional so older clients are unaffected.
    string LocationTypeName = "",
    int MaxPallets = 1,
    int? PalletsUsed = null);

/// <summary>Where the boxes left at a pick location could go: locations of the warehouse that can take them under the pallet-size
/// rules - ones already holding the same SKU first (consolidation), then empty ground-level locations and floor locations with a free
/// pallet, then empty locations of the lowest levels. Racks holding other materials, and locations the material's storage rule forbids,
/// are not suggested.</summary>
public sealed record GetRelocationSuggestionsQuery(int PickId, decimal QuantityBoxes, int Take = 8)
    : IRequest<IReadOnlyList<RelocationSuggestionDto>>;

public sealed class GetRelocationSuggestionsHandler(IApplicationDbContext db)
    : IRequestHandler<GetRelocationSuggestionsQuery, IReadOnlyList<RelocationSuggestionDto>>
{
    public async Task<IReadOnlyList<RelocationSuggestionDto>> Handle(GetRelocationSuggestionsQuery request, CancellationToken cancellationToken)
    {
        var pick = await db.PulloutPicks.AsNoTracking()
            .Include(p => p.PulloutTransactionLine).ThenInclude(l => l.Material)
            .Include(p => p.PulloutTransactionLine).ThenInclude(l => l.PulloutTransaction)
            .FirstOrDefaultAsync(p => p.Id == request.PickId, cancellationToken)
            ?? throw new NotFoundException(nameof(PulloutPick), request.PickId);
        var materialId = pick.PulloutTransactionLine.MaterialId;
        var palletSize = pick.PulloutTransactionLine.Material.PalletCapacityBoxes;
        var warehouseId = pick.PulloutTransactionLine.PulloutTransaction.WarehouseId;
        var quantity = Math.Max(0m, request.QuantityBoxes);

        var positions = await db.PalletPositions.AsNoTracking()
            .Where(p => p.IsActive && p.Id != pick.PalletPositionId
                && p.LocationSubtypeId == LocationSubtypeIds.Good && p.Rack.WarehouseId == warehouseId)
            .Select(p => new
            {
                Position = p,
                RackCode = p.Rack.Code,
                Stock = p.StockBatches.Where(b => b.QuantityBoxes > 0 && b.Material.IsActive)
                    .Select(b => new { b.MaterialId, b.QuantityBoxes, b.Material.PalletCapacityBoxes }).ToList(),
                Reserved = db.InwardPutaways
                    .Where(r => r.PalletPositionId == p.Id && !r.IsConfirmed && r.ExcludedLocation == null
                        && !r.InwardTransactionLine.InwardTransaction.IsRejected)
                    .Select(r => new { r.InwardTransactionLine.MaterialId, r.QuantityBoxes }).ToList()
            })
            .ToListAsync(cancellationToken);

        // Floor locations hold several materials, counted by pallet (boxes still waiting to be picked there included); a location the
        // material's storage rule forbids is never suggested.
        var rules = await StorageRules.LoadAsync(db, [materialId], cancellationToken);
        var waiting = await StorageGuard.WaitingPicksAsync(db, rules, positions.Select(p => p.Position), cancellationToken);
        var mixedContents = positions.Where(p => rules.IsMixed(p.Position)).ToDictionary(
            p => p.Position.Id,
            p => p.Stock.Select(s => new LocationContent(s.MaterialId, null, s.QuantityBoxes))
                .Concat(p.Reserved.Select(r => new LocationContent(r.MaterialId, null, r.QuantityBoxes)))
                .Concat(waiting.TryGetValue(p.Position.Id, out var picks) ? picks : [])
                .ToList());
        await StorageGuard.LoadContentMaterialsAsync(db, rules, mixedContents.Values.SelectMany(c => c), cancellationToken);
        var typeNames = await db.LocationTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.DisplayName, cancellationToken);
        string TypeName(PalletPosition position) => typeNames.GetValueOrDefault(position.LocationTypeId, "");

        var suggestions = new List<(int Rank, RelocationSuggestionDto Dto, int Level, string Rack, int Column)>();
        foreach (var row in positions)
        {
            var p = row.Position;
            if (rules.Restriction(materialId, p) is not null)
            {
                continue;
            }

            // A free virtual location is not a bin to hand out here; an in-use one only helps when it holds this very SKU.
            var sameMaterial = row.Stock.Any(s => s.MaterialId == materialId);
            var reserved = row.Reserved.Sum(r => r.QuantityBoxes);
            var empty = row.Stock.Count == 0 && reserved == 0;
            if (p.IsVirtual && !sameMaterial)
            {
                continue;
            }

            if (mixedContents.TryGetValue(p.Id, out var contents))
            {
                var free = StorageGuard.SpareBoxes(rules, p, materialId, contents);
                if (free < quantity || free <= 0)
                {
                    continue;
                }

                var (floorRank, floorReason) = sameMaterial
                    ? (0, $"Already holds this SKU - {free:0.###} box(es) free")
                    : contents.Any(c => c.Boxes > 0)
                        ? (1, $"Free pallet in a shared floor location - {free:0.###} box(es) free")
                        : (1, "Empty floor location");
                suggestions.Add((floorRank, new RelocationSuggestionDto(p.Id, p.LocationCode, p.Level, p.IsVirtual, free, floorReason,
                    TypeName(p), p.MaxPallets, rules.PalletsUsed(p, contents.Where(c => c.Boxes > 0).Select(c => (c.MaterialId, c.Boxes)))), p.Level, row.RackCode, p.Column));
                continue;
            }

            if (!sameMaterial && !empty)
            {
                continue; // holds another material: not offered as a default
            }

            var capacity = PalletCapacityCalculator.EffectiveCapacityBoxes(
                p.MaxPallets, row.Stock.Select(s => s.PalletCapacityBoxes).Append(palletSize));
            var spare = capacity - row.Stock.Sum(s => s.QuantityBoxes) - reserved;
            if (spare < quantity || spare <= 0)
            {
                continue;
            }

            var (rank, reason) = sameMaterial
                ? (0, $"Already holds this SKU - {spare:0.###} box(es) free")
                : p.Level == 1
                    ? (1, "Empty ground-level location")
                    : (2, $"Empty location (level {p.Level})");
            suggestions.Add((rank, new RelocationSuggestionDto(p.Id, p.LocationCode, p.Level, p.IsVirtual, spare, reason, TypeName(p), p.MaxPallets), p.Level, row.RackCode, p.Column));
        }

        return suggestions
            .OrderBy(s => s.Rank).ThenBy(s => s.Level).ThenBy(s => s.Rack, StringComparer.Ordinal).ThenBy(s => s.Column)
            .Take(Math.Max(1, request.Take))
            .Select(s => s.Dto)
            .ToList();
    }
}

/// <summary>What is left on the shelf at a pick's location for its material + PKM right now (after the order's own deduction), so the
/// picker can be offered "move the remaining X boxes" before confirming.</summary>
public sealed record PickRemainderDto(int PickId, string LocationCode, decimal PlannedBoxes, decimal RemainingBoxes, bool IsPicked);

public sealed record GetPickRemainderQuery(int PickId) : IRequest<PickRemainderDto>;

public sealed class GetPickRemainderHandler(IApplicationDbContext db) : IRequestHandler<GetPickRemainderQuery, PickRemainderDto>
{
    public async Task<PickRemainderDto> Handle(GetPickRemainderQuery request, CancellationToken cancellationToken)
    {
        var pick = await db.PulloutPicks.AsNoTracking()
            .Include(p => p.PalletPosition)
            .Include(p => p.PulloutTransactionLine).ThenInclude(l => l.PulloutTransaction)
            .FirstOrDefaultAsync(p => p.Id == request.PickId, cancellationToken)
            ?? throw new NotFoundException(nameof(PulloutPick), request.PickId);
        var remaining = await db.StockBatches.AsNoTracking()
            .Where(b => b.PalletPositionId == pick.PalletPositionId && b.MaterialId == pick.PulloutTransactionLine.MaterialId && b.MfgMonth == pick.MfgMonth && b.StockSubtypeId == LocationSubtypeIds.Good)
            .SumAsync(b => (decimal?)b.QuantityBoxes, cancellationToken) ?? 0m;
        if (!pick.PulloutTransactionLine.PulloutTransaction.IsConfirmed)
        {
            var legacyReservations = await db.PulloutPicks.AsNoTracking()
                .Where(p => p.PalletPositionId == pick.PalletPositionId
                    && p.MfgMonth == pick.MfgMonth
                    && p.PulloutTransactionLine.MaterialId == pick.PulloutTransactionLine.MaterialId
                    && !p.PulloutTransactionLine.PulloutTransaction.IsConfirmed
                    && !p.PulloutTransactionLine.PulloutTransaction.IsRejected)
                .SumAsync(p => (decimal?)p.QuantityBoxes, cancellationToken) ?? 0m;
            remaining = Math.Max(0m, remaining - legacyReservations);
        }
        return new PickRemainderDto(pick.Id, pick.PalletPosition.LocationCode, pick.QuantityBoxes, remaining, pick.PickedAt is not null);
    }
}
