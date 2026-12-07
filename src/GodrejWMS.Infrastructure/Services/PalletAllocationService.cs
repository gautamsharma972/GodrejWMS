using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.StockMaster;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Domain.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GodrejWMS.Infrastructure.Services;

/// <summary>
/// Put-away engine for FMCG pallet storage. AOP Description location preferences are the outermost tier:
/// the complete allocation sequence runs inside the ranges configured for the material's AOP Description first,
/// then repeats outside those ranges only for any quantity that remains. Within each phase the
/// three existing tiers remain, in order: (1) top up positions already
/// holding the exact same SKU + PKM + subtype; (2) for a SKU that already has stock/reservations
/// somewhere, consolidate into that rack first (ranked by existing concentration, then by other
/// racks in Code order), across every level, so the same SKU doesn't scatter needlessly; (3) fall
/// back to the original unrestricted best-scoring empty location (subtype, SKU velocity, season,
/// zone) — this also covers a brand-new SKU's very first placement, and anything Tier 2 couldn't
/// place.
///
/// Warehouses can disable PKM mixing. In that mode, both the exact-match top-up tier and the
/// consolidation tier reject a position that already contains or reserves another PKM for the
/// material; empty positions and positions containing only the incoming PKM remain eligible.
///
/// Within a tier, positions are ranked lexicographically, most to least significant: zone/velocity
/// fit (<see cref="ScoreLocation"/>), then Design Code proximity (prefer a rack already holding the
/// same Design Code), then the physical Rack -> Column -> Level fill sequence: a column is filled
/// from Level 1 upward (A-01-01, A-01-02, ...) before moving to the next column. Box weight
/// deliberately does not reorder levels - doing so made fills level-major across the whole rack
/// (A-01-01, A-02-01, A-03-01, ...). This is deliberately independent of <see cref="PalletPosition.DistancePriority"/>, which stays level-major and keeps
/// driving Pullout's separate FIFO picking order - fill order and pick order are different
/// concerns and are allowed to differ.
///
/// Before any of the above: if a material has <see cref="Material.RequirePreferredZone"/> set,
/// candidates are hard-filtered down to <see cref="Material.PreferredZoneTypeId"/> up front (see
/// <c>requiredZoneTypeId</c> in <see cref="AllocateAsync"/>), across every tier including topping
/// up the material's own existing stock. This defaults to off, in which case
/// <see cref="Material.PreferredZoneTypeId"/> stays purely a soft <see cref="ScoreLocation"/> nudge.
/// </summary>
public class PalletAllocationService(
    IApplicationDbContext db,
    IDateTimeProvider clock,
    ILogger<PalletAllocationService>? logger = null) : IPalletAllocationService
{
    private readonly ILogger _log = logger ?? NullLogger<PalletAllocationService>.Instance;

    public async Task<InwardAllocationResult> AllocateAsync(
        int materialId,
        decimal quantityBoxes,
        int? mfgMonth,
        int warehouseId,
        int stockSubtypeId = LocationSubtypeIds.Good,
        int? excludeInwardTransactionLineId = null,
        bool allowVirtualOverflow = false,
        CancellationToken cancellationToken = default)
    {
        var material = await db.Materials
            .AsNoTracking()
            .FirstAsync(m => m.Id == materialId, cancellationToken);
        // Existing warehouses default to allowing PKM mixing. The nullable projection also keeps
        // isolated service tests/backward-compatible callers on the historical behavior when
        // their lightweight data setup does not materialize a Warehouse row.
        var allowPkmMixing = await db.Warehouses
            .AsNoTracking()
            .Where(w => w.Id == warehouseId)
            .Select(w => (bool?)w.AllowPkmMixing)
            .SingleOrDefaultAsync(cancellationToken) ?? true;
        var activeSeasonId = await GetActiveSeasonAsync(cancellationToken);
        var stockSubtypeCode = await db.LocationSubtypes
            .AsNoTracking()
            .Where(s => s.Id == stockSubtypeId)
            .Select(s => s.Code)
            .FirstOrDefaultAsync(cancellationToken) ?? "Unknown";
        var remaining = quantityBoxes;
        var lines = new List<InwardAllocationLine>();
        var reservedByPosition = new Dictionary<int, decimal>();

        var pendingReservations = await db.InwardPutaways
            .AsNoTracking()
            .Where(p => !p.IsConfirmed && p.InwardTransactionLine.Material.IsActive
                && (excludeInwardTransactionLineId == null || p.InwardTransactionLineId != excludeInwardTransactionLineId))
            .Select(p => new PendingReservation(
                p.PalletPositionId,
                p.PalletPosition.RackId,
                p.InwardTransactionLine.MaterialId,
                p.InwardTransactionLine.MfgMonth,
                p.PalletPosition.LocationSubtypeId,
                p.QuantityBoxes))
            .ToListAsync(cancellationToken);

        // Hard constraint: a material that requires its preferred zone can never be placed
        // outside it - not even to top up its own existing stock or consolidate within a rack.
        // (When RequirePreferredZone is false, PreferredZoneTypeId stays a soft ScoreLocation
        // nudge and every position here remains eligible.)
        var requiredZoneTypeId = material.RequirePreferredZone ? material.PreferredZoneTypeId : null;

        // Same kind of hard constraint for a Design Type flagged "ground floor only": its materials are never placed
        // above level 1, whatever room is free upstairs. The tiers below then run unchanged over ground positions only
        // (a ground position that already holds another material is skipped by them, as for any material).
        var groundFloorOnly = await GroundFloorRule.IsRestrictedAsync(db, material.DesignType, cancellationToken);

        var candidatePositions = await db.PalletPositions
            .Where(p => p.IsActive && p.LocationSubtypeId == stockSubtypeId && p.Rack.WarehouseId == warehouseId
                && (requiredZoneTypeId == null || p.ZoneTypeId == requiredZoneTypeId)
                && (!groundFloorOnly || p.Level == GroundFloorRule.GroundLevel)
                // A virtual location is only a candidate while it holds this warehouse's overflow stock (Tier 1 top-up below);
                // a FREE one is never a candidate - it is handed out by the virtual-location service when nothing physical fits.
                && (!p.IsVirtual || p.VirtualStatus == VirtualLocationStatus.InUse)
                // GIT stock is real but only ever reachable through a deliberate manual placement, never automatic allocation.
                && p.ZoneTypeId != ZoneTypeIds.Git)
            .Include(p => p.Rack)
            .Include(p => p.StockBatches.Where(b => b.Material.IsActive))
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        // A location with a pick the picker has not submitted yet (GIT-OUT) is not physically free: never suggest it, in any tier.
        var pickPending = await StockFlowStatus.PickPendingPositionsAsync(db, warehouseId, cancellationToken);
        var pickPendingSkipped = candidatePositions.RemoveAll(p => pickPending.ContainsKey(p.Id));

        var preferredPositionIds = await GetAopPreferredPositionIdsAsync(
            material, warehouseId, candidatePositions, cancellationToken);
        var oldestMfgMonth = await db.StockBatches
            .Where(b => b.MaterialId == materialId && b.StockSubtypeId == stockSubtypeId && b.QuantityBoxes > 0
                && b.PalletPosition.Rack.WarehouseId == warehouseId)
            .MinAsync(b => (int?)b.MfgMonth, cancellationToken);
        var racksWithSameDesignType = await GetRacksWithSameDesignTypeAsync(
            candidatePositions, pendingReservations, material, cancellationToken);
        var hasAnchor = candidatePositions.Any(p => p.StockBatches.Any(b => b.MaterialId == materialId && b.QuantityBoxes > 0))
            || pendingReservations.Any(r => r.MaterialId == materialId && r.StockSubtypeId == stockSubtypeId && r.QuantityBoxes > 0);

        // A configured AOP Description range outranks every legacy preference. Run the unchanged allocation
        // tiers over the union of preferred ranges first, then use all remaining locations as the
        // fallback. This lets an AOP Description span multiple racks without making the mapping a hard gate.
        if (preferredPositionIds.Count > 0)
        {
            remaining = AllocateCandidatePhase(
                candidatePositions.Where(p => preferredPositionIds.Contains(p.Id)).ToList(),
                pendingReservations, reservedByPosition, lines, materialId, stockSubtypeId, material,
                activeSeasonId, mfgMonth, oldestMfgMonth, allowPkmMixing, racksWithSameDesignType,
                hasAnchor, remaining, isAopPreferredPhase: true);
        }

        if (remaining > 0)
        {
            remaining = AllocateCandidatePhase(
                candidatePositions.Where(p => !preferredPositionIds.Contains(p.Id)).ToList(),
                pendingReservations, reservedByPosition, lines, materialId, stockSubtypeId, material,
                activeSeasonId, mfgMonth, oldestMfgMonth, allowPkmMixing, racksWithSameDesignType,
                hasAnchor, remaining, isAopPreferredPhase: false);
        }

        // Pallets that no physical location could take go to virtual locations - one per pallet, sized by the same
        // capacity function as a physical bin. The caller acquires them (this method stays a read-only computation).
        // A material pinned to a zone cannot be placed in the Overflow zone, so it keeps failing as before.
        IReadOnlyList<decimal>? overflowChunks = null;
        if (remaining > 0 && allowVirtualOverflow && stockSubtypeId == LocationSubtypeIds.Good && requiredZoneTypeId is null)
        {
            var chunkCapacity = PalletCapacityCalculator.EffectiveCapacityBoxes(1, material.PalletCapacityBoxes);
            if (chunkCapacity > 0)
            {
                var chunks = new List<decimal>();
                for (var left = remaining; left > 0; left -= chunkCapacity)
                {
                    chunks.Add(Math.Min(left, chunkCapacity));
                }

                overflowChunks = chunks;
                remaining = 0;
            }
        }

        var allocated = quantityBoxes - remaining;
        var status = remaining <= 0
            ? AllocationStatus.Fulfilled
            : allocated > 0
                ? AllocationStatus.Partial
                : AllocationStatus.Failed;

        var remarks = status == AllocationStatus.Fulfilled
            ? null
            : groundFloorOnly
                ? GroundFloorRule.NoEmptyGroundMessage(material.DesignType, remaining,
                    DescribeGroundLocations(candidatePositions, pendingReservations, reservedByPosition, material))
            : requiredZoneTypeId.HasValue
                ? $"No eligible capacity in this SKU's required zone - {remaining:0.###} box(es) could not be reserved in a matching {stockSubtypeCode} location."
                : $"Warehouse at capacity - {remaining:0.###} box(es) could not be reserved in a matching {stockSubtypeCode} location.";
        if (remarks is not null && pickPendingSkipped > 0)
        {
            remarks += $" {pickPendingSkipped} location(s) skipped: pick pending (GIT-OUT).";
        }

        return new InwardAllocationResult(status, allocated, lines, remarks, overflowChunks);
    }

    /// <summary>Why the ground-floor locations could not take more of a ground-floor-only material: of the ground
    /// locations considered, how many hold another material, how many are full, and how many are otherwise unusable.</summary>
    private static string DescribeGroundLocations(
        List<PalletPosition> groundPositions,
        IReadOnlyList<PendingReservation> pendingReservations,
        Dictionary<int, decimal> reservedByPosition,
        Material material)
    {
        if (groundPositions.Count == 0)
        {
            return "There are no active ground-floor locations available for this material in this warehouse"
                + (material.RequirePreferredZone ? " and its required zone." : ".");
        }

        var otherMaterial = groundPositions.Count(p =>
            p.StockBatches.Any(b => b.QuantityBoxes > 0 && b.MaterialId != material.Id)
            || pendingReservations.Any(r => r.PalletPositionId == p.Id && r.QuantityBoxes > 0 && r.MaterialId != material.Id));
        var full = groundPositions.Count(p =>
            !(p.StockBatches.Any(b => b.QuantityBoxes > 0 && b.MaterialId != material.Id)
              || pendingReservations.Any(r => r.PalletPositionId == p.Id && r.QuantityBoxes > 0 && r.MaterialId != material.Id))
            && SpareCapacity(p, material, pendingReservations, reservedByPosition) <= 0);
        var other = groundPositions.Count - otherMaterial - full;

        return $"Of {groundPositions.Count} ground-floor location(s): {otherMaterial} hold another material or reservation, {full} are full"
            + (other > 0 ? $", {other} cannot take it (for example a different PKM where PKM mixing is off)." : ".");
    }

    private static decimal AllocateCandidatePhase(
        List<PalletPosition> positions,
        IReadOnlyList<PendingReservation> pendingReservations,
        Dictionary<int, decimal> reservedByPosition,
        List<InwardAllocationLine> lines,
        int materialId,
        int stockSubtypeId,
        Material material,
        int activeSeasonId,
        int? incomingMfgMonth,
        int? oldestMfgMonth,
        bool allowPkmMixing,
        HashSet<int> racksWithSameDesignType,
        bool hasAnchor,
        decimal remaining,
        bool isAopPreferredPhase)
    {
        // With no PKM at all (the Pickers' "Inward without PKM" flow), there is nothing for Tier 1
        // (same-SKU+PKM top-up) or Tier 2 (same-rack consolidation) to match against - both are
        // skipped entirely and every box goes straight to Tier 3 below, landing on a genuinely
        // empty pallet position.
        var physicalPositions = positions.Where(p => !p.IsVirtual).ToList();
        if (incomingMfgMonth is { } knownMfgMonth)
        {
            // Tier 1 also tops up this SKU+PKM's overflow pallets, exactly like a physical partial pallet - but only after
            // the physical ones (a virtual location is the last resort for new stock, not a preferred home).
            foreach (var position in positions
                .Where(p => (HasSameSkuPkmStock(p, materialId, knownMfgMonth, stockSubtypeId)
                        || HasSameSkuPkmReservation(p.Id, pendingReservations, materialId, knownMfgMonth, stockSubtypeId))
                    && (allowPkmMixing || !HasDifferentPkmForMaterial(p, materialId, knownMfgMonth, pendingReservations)))
                .OrderBy(p => p.IsVirtual)
                .ThenBy(p => ScoreLocation(p, material, activeSeasonId, incomingMfgMonth, oldestMfgMonth: null))
                .ThenBy(p => p.Rack.Code)
                .ThenBy(p => p.Column)
                .ThenBy(p => p.Level))
            {
                remaining = ReserveAtPosition(position, material, pendingReservations, reservedByPosition, lines,
                    remaining, isAopPreferredPhase ? "AOP-preferred range · Same SKU + PKM top-up" : "Same SKU + PKM top-up");
                if (remaining <= 0)
                {
                    return 0;
                }
            }

            if (hasAnchor)
            {
                remaining = FillSameRackConsolidation(
                    physicalPositions, pendingReservations, reservedByPosition, lines,
                    materialId, stockSubtypeId, material, activeSeasonId, knownMfgMonth, oldestMfgMonth,
                    allowPkmMixing, remaining, isAopPreferredPhase);
            }
        }

        foreach (var position in physicalPositions
            // A depleted batch row (quantity 0, e.g. left behind after stock was moved out) does not make a location non-empty.
            .Where(p => !p.StockBatches.Any(b => b.QuantityBoxes > 0) && !HasAnyReservation(p.Id, pendingReservations) && !reservedByPosition.ContainsKey(p.Id))
            .OrderBy(p => ScoreLocation(p, material, activeSeasonId, incomingMfgMonth, oldestMfgMonth))
            .ThenByDescending(p => racksWithSameDesignType.Contains(p.RackId))
            .ThenBy(p => p.Rack.Code)
            .ThenBy(p => p.Column)
            .ThenBy(p => p.Level))
        {
            var reason = AllocationReason(position, material, activeSeasonId, incomingMfgMonth,
                oldestMfgMonth, racksWithSameDesignType.Contains(position.RackId));
            remaining = ReserveAtPosition(position, material, pendingReservations, reservedByPosition, lines,
                remaining, isAopPreferredPhase ? $"AOP-preferred range · {reason}" : reason);
            if (remaining <= 0)
            {
                return 0;
            }
        }

        return remaining;
    }

    private static decimal ReserveAtPosition(
        PalletPosition position,
        Material material,
        IReadOnlyList<PendingReservation> pendingReservations,
        Dictionary<int, decimal> reservedByPosition,
        List<InwardAllocationLine> lines,
        decimal remaining,
        string reason)
    {
        var spare = SpareCapacity(position, material, pendingReservations, reservedByPosition);
        if (spare <= 0 || remaining <= 0)
        {
            return remaining;
        }

        var take = Math.Min(remaining, spare);
        AddReservation(reservedByPosition, position.Id, take);
        lines.Add(new InwardAllocationLine(position.LocationCode, take, reason));
        return remaining - take;
    }

    /// <summary>
    /// Tier 2: for a SKU that already has stock/reservations somewhere, prefer consolidating new
    /// quantity into the rack(s) it's already concentrated in — ranked by existing quantity of
    /// this material (descending), then every other rack by Code — across every level. Candidates
    /// must be empty or already hold this same material (never a different one). Returns the
    /// quantity still remaining.
    /// </summary>
    private static decimal FillSameRackConsolidation(
        List<PalletPosition> candidatePositions,
        IReadOnlyList<PendingReservation> pendingReservations,
        Dictionary<int, decimal> reservedByPosition,
        List<InwardAllocationLine> lines,
        int materialId,
        int stockSubtypeId,
        Material material,
        int activeSeasonId,
        int incomingMfgMonth,
        int? oldestMfgMonth,
        bool allowPkmMixing,
        decimal remaining,
        bool isAopPreferredPhase)
    {
        var rackQuantities = new Dictionary<int, decimal>();
        foreach (var position in candidatePositions)
        {
            var qty = position.StockBatches.Where(b => b.MaterialId == materialId && b.QuantityBoxes > 0).Sum(b => b.QuantityBoxes);
            if (qty > 0)
            {
                rackQuantities[position.RackId] = rackQuantities.GetValueOrDefault(position.RackId) + qty;
            }
        }

        foreach (var reservation in pendingReservations.Where(r => r.MaterialId == materialId && r.StockSubtypeId == stockSubtypeId && r.QuantityBoxes > 0))
        {
            rackQuantities[reservation.RackId] = rackQuantities.GetValueOrDefault(reservation.RackId) + reservation.QuantityBoxes;
        }

        var rackCodeById = candidatePositions
            .GroupBy(p => p.RackId)
            .ToDictionary(g => g.Key, g => g.First().Rack.Code);

        var rankedRackIds = rackCodeById.Keys
            .Where(id => rackQuantities.GetValueOrDefault(id) > 0)
            .OrderByDescending(id => rackQuantities[id])
            .ThenBy(id => rackCodeById[id], StringComparer.Ordinal)
            .Concat(rackCodeById.Keys
                .Where(id => rackQuantities.GetValueOrDefault(id) <= 0)
                .OrderBy(id => rackCodeById[id], StringComparer.Ordinal))
            .ToList();

        foreach (var rackId in rankedRackIds)
        {
            if (remaining <= 0)
            {
                break;
            }

            var rackCandidates = candidatePositions
                .Where(p => p.RackId == rackId && IsConsolidationEligible(
                    p, materialId, incomingMfgMonth, allowPkmMixing, pendingReservations))
                .OrderBy(p => ScoreLocation(p, material, activeSeasonId, incomingMfgMonth, oldestMfgMonth))
                .ThenBy(p => p.Column)
                .ThenBy(p => p.Level);

            foreach (var position in rackCandidates)
            {
                if (remaining <= 0)
                {
                    break;
                }

                var spare = SpareCapacity(position, material, pendingReservations, reservedByPosition);
                if (spare <= 0)
                {
                    continue;
                }

                var take = Math.Min(remaining, spare);
                AddReservation(reservedByPosition, position.Id, take);
                remaining -= take;
                lines.Add(new InwardAllocationLine(position.LocationCode, take,
                    isAopPreferredPhase ? "AOP-preferred range · Same-rack consolidation" : "Same-rack consolidation"));
            }
        }

        return remaining;
    }

    private static bool IsConsolidationEligible(
        PalletPosition position,
        int materialId,
        int incomingMfgMonth,
        bool allowPkmMixing,
        IReadOnlyList<PendingReservation> pendingReservations)
    {
        var hasOtherMaterialStock = position.StockBatches.Any(b => b.QuantityBoxes > 0 && b.MaterialId != materialId);
        var hasOtherMaterialReservation = pendingReservations.Any(r => r.PalletPositionId == position.Id && r.QuantityBoxes > 0 && r.MaterialId != materialId);
        if (hasOtherMaterialStock || hasOtherMaterialReservation)
        {
            return false;
        }

        if (allowPkmMixing)
        {
            return true;
        }

        return !HasDifferentPkmForMaterial(position, materialId, incomingMfgMonth, pendingReservations);
    }

    private static bool HasDifferentPkmForMaterial(
        PalletPosition position,
        int materialId,
        int incomingMfgMonth,
        IReadOnlyList<PendingReservation> pendingReservations) =>
        position.StockBatches.Any(b =>
            b.QuantityBoxes > 0 && b.MaterialId == materialId && b.MfgMonth != incomingMfgMonth)
        || pendingReservations.Any(r =>
            r.PalletPositionId == position.Id && r.QuantityBoxes > 0
            && r.MaterialId == materialId && r.MfgMonth != incomingMfgMonth);

    private static bool HasSameSkuPkmStock(PalletPosition position, int materialId, int mfgMonth, int stockSubtypeId) =>
        position.StockBatches.Any(b => b.MaterialId == materialId && b.MfgMonth == mfgMonth && b.StockSubtypeId == stockSubtypeId && b.QuantityBoxes > 0);

    private static bool HasSameSkuPkmReservation(int palletPositionId, IReadOnlyList<PendingReservation> reservations, int materialId, int mfgMonth, int stockSubtypeId) =>
        reservations.Any(r => r.PalletPositionId == palletPositionId && r.MaterialId == materialId && r.MfgMonth == mfgMonth && r.StockSubtypeId == stockSubtypeId && r.QuantityBoxes > 0);

    private static bool HasAnyReservation(int palletPositionId, IReadOnlyList<PendingReservation> reservations) =>
        reservations.Any(r => r.PalletPositionId == palletPositionId && r.QuantityBoxes > 0);

    private static void AddReservation(IDictionary<int, decimal> reservations, int palletPositionId, decimal quantityBoxes)
    {
        reservations[palletPositionId] = reservations.TryGetValue(palletPositionId, out var existing)
            ? existing + quantityBoxes
            : quantityBoxes;
    }

    private static decimal SpareCapacity(
        PalletPosition position,
        Material material,
        IReadOnlyList<PendingReservation> pendingReservations,
        IReadOnlyDictionary<int, decimal> reservedByPosition)
    {
        var occupied = position.StockBatches.Sum(b => b.QuantityBoxes)
            + pendingReservations.Where(r => r.PalletPositionId == position.Id).Sum(r => r.QuantityBoxes)
            + (reservedByPosition.TryGetValue(position.Id, out var reserved) ? reserved : 0m);
        var effectiveCapacity = PalletCapacityCalculator.EffectiveCapacityBoxes(position, material);
        return effectiveCapacity - occupied;
    }

    private async Task<int> GetActiveSeasonAsync(CancellationToken cancellationToken)
    {
        var month = clock.UtcNow.Month;
        return await db.SeasonMonthMaps
            .AsNoTracking()
            .Where(m => m.Month == month)
            .Select(m => (int?)m.SeasonId)
            .FirstOrDefaultAsync(cancellationToken) ?? SeasonIds.Rainy;
    }

    private static string AllocationReason(
        PalletPosition position,
        Material material,
        int activeSeasonId,
        int? incomingMfgMonth,
        int? oldestMfgMonth,
        bool sameDesignCodeInRack)
    {
        var isCurrentSeason = material.SeasonId == activeSeasonId;
        var isFast = material.MovementTypeId == SkuMovementTypeIds.FastMoving;

        if (position.ZoneTypeId == ZoneTypeIds.DispatchNear && isFast && isCurrentSeason)
        {
            return "Fast current-season SKU in dispatch-near zone";
        }

        if (position.ZoneTypeId == ZoneTypeIds.Fast && isFast)
        {
            return "Fast-moving SKU in fast zone";
        }

        if (position.ZoneTypeId == ZoneTypeIds.Seasonal && isCurrentSeason)
        {
            return "Current-season SKU in seasonal zone";
        }

        if (material.PreferredZoneTypeId.HasValue && position.ZoneTypeId == material.PreferredZoneTypeId.Value)
        {
            return material.RequirePreferredZone
                ? "This SKU's required zone"
                : "Preferred zone for this SKU";
        }

        if (sameDesignCodeInRack)
        {
            return "Near existing stock of the same Design Code";
        }

        if (oldestMfgMonth.HasValue && incomingMfgMonth.HasValue && incomingMfgMonth.Value > oldestMfgMonth.Value)
        {
            return "Empty location selected after preserving older stock priority";
        }

        return "Next in fill sequence (column by column, bottom to top)";
    }

    /// <summary>
    /// Zone/velocity/season fit only - the dominant ranking tier. Design Code proximity, weight,
    /// and the Rack -&gt; Column -&gt; Level fill sequence are applied as separate <c>ThenBy</c>
    /// tie-break tiers by the caller (see the class-level remarks), not folded in here, so each
    /// stays a clean, independently reasoned-about priority rather than a magic-number blend.
    /// </summary>
    private static int ScoreLocation(
        PalletPosition position,
        Material material,
        int activeSeasonId,
        int? incomingMfgMonth,
        int? oldestMfgMonth)
    {
        var isCurrentSeason = material.SeasonId == activeSeasonId;
        var isFast = material.MovementTypeId == SkuMovementTypeIds.FastMoving;

        var score = position.ZoneTypeId switch
        {
            ZoneTypeIds.DispatchNear when isFast && isCurrentSeason => 0,
            ZoneTypeIds.Fast when isFast => 20,
            ZoneTypeIds.Seasonal when isCurrentSeason => 30,
            ZoneTypeIds.Reserve when !isFast => 45,
            ZoneTypeIds.DispatchNear => 80,
            ZoneTypeIds.Fast => 90,
            ZoneTypeIds.Seasonal => 95,
            _ => 110
        };

        // Soft preference only: nudges the score, never gates placement the way the zone
        // switch above does, so an unmatched/absent preference can never block a valid put-away.
        if (material.PreferredZoneTypeId.HasValue && position.ZoneTypeId == material.PreferredZoneTypeId.Value)
        {
            score -= 12;
        }

        if (oldestMfgMonth.HasValue && incomingMfgMonth.HasValue && incomingMfgMonth.Value > oldestMfgMonth.Value)
        {
            score += 50;
        }

        if (position.LocationTypeId != LocationTypeIds.Rack)
        {
            score += 25;
        }

        return score;
    }

    /// <summary>
    /// Racks that already hold stock or a pending reservation of a material sharing this
    /// material's Design Code (soft priority: prefer nearby placement, but never the same
    /// location - that would violate the no-mixing rule, already enforced by the candidate
    /// filters upstream).
    /// </summary>
    private async Task<HashSet<int>> GetRacksWithSameDesignTypeAsync(
        List<PalletPosition> candidatePositions,
        IReadOnlyList<PendingReservation> pendingReservations,
        Material material,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(material.DesignType))
        {
            return [];
        }

        var involvedMaterialIds = candidatePositions
            .SelectMany(p => p.StockBatches.Where(b => b.QuantityBoxes > 0).Select(b => b.MaterialId))
            .Concat(pendingReservations.Where(r => r.QuantityBoxes > 0).Select(r => r.MaterialId))
            .Distinct()
            .ToList();

        if (involvedMaterialIds.Count == 0)
        {
            return [];
        }

        var designTypeByMaterialId = await db.Materials
            .AsNoTracking()
            .Where(m => involvedMaterialIds.Contains(m.Id))
            .Select(m => new { m.Id, m.DesignType })
            .ToDictionaryAsync(m => m.Id, m => m.DesignType, cancellationToken);

        return candidatePositions
            .Where(p => p.StockBatches.Any(b => b.QuantityBoxes > 0 && designTypeByMaterialId.GetValueOrDefault(b.MaterialId) == material.DesignType))
            .Select(p => p.RackId)
            .Concat(pendingReservations
                .Where(r => r.QuantityBoxes > 0 && designTypeByMaterialId.GetValueOrDefault(r.MaterialId) == material.DesignType)
                .Select(r => r.RackId))
            .ToHashSet();
    }

    private async Task<HashSet<int>> GetAopPreferredPositionIdsAsync(
        Material material,
        int warehouseId,
        IReadOnlyCollection<PalletPosition> candidates,
        CancellationToken cancellationToken)
    {
        if (!material.AopDescriptionId.HasValue)
        {
            _log.LogWarning(
                "Material {MaterialNumber} (id {MaterialId}) has no AOP Description, so no AOP location preference can apply; using the standard put-away logic.",
                material.MaterialNumber, material.Id);
            return [];
        }

        var aopDescriptionId = material.AopDescriptionId.Value;
        var ranges = await db.AopDescriptionLocationPreferences
            .AsNoTracking()
            .Where(x => x.IsActive && x.AopDescriptionId == aopDescriptionId
                && x.FromPalletPosition.Rack.WarehouseId == warehouseId
                && x.ToPalletPosition.Rack.WarehouseId == warehouseId)
            .Select(x => new
            {
                RackId = x.FromPalletPosition.RackId,
                FromColumn = x.FromPalletPosition.Column,
                ToColumn = x.ToPalletPosition.Column,
                FromLevel = x.FromPalletPosition.Level,
                ToLevel = x.ToPalletPosition.Level
            })
            .ToListAsync(cancellationToken);

        var preferred = candidates
            .Where(position => ranges.Any(range =>
                position.RackId == range.RackId
                && position.Column >= range.FromColumn && position.Column <= range.ToColumn
                && position.Level >= range.FromLevel && position.Level <= range.ToLevel))
            .Select(position => position.Id)
            .ToHashSet();

        if (ranges.Count == 0)
        {
            _log.LogInformation(
                "No active AOP location preference for AOP Description {AopDescriptionId} in warehouse {WarehouseId} (material {MaterialNumber}); using the standard put-away logic.",
                aopDescriptionId, warehouseId, material.MaterialNumber);
        }
        else if (preferred.Count == 0)
        {
            _log.LogInformation(
                "AOP Description {AopDescriptionId} has {RangeCount} preference range(s) in warehouse {WarehouseId}, but none contain an eligible position for material {MaterialNumber}; using the standard put-away logic.",
                aopDescriptionId, ranges.Count, warehouseId, material.MaterialNumber);
        }

        return preferred;
    }

    private sealed record PendingReservation(int PalletPositionId, int RackId, int MaterialId, int? MfgMonth, int StockSubtypeId, decimal QuantityBoxes);
}
