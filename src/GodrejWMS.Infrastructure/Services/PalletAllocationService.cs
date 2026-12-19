using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.StockMaster;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GodrejWMS.Infrastructure.Services;

/// <summary>
/// Put-away engine for FMCG pallet storage.
///
/// <b>Phases</b>, in order, each running the same three tiers over its own locations:
/// <list type="number">
/// <item>The AOP Description's mapped ranges, by priority (1 first; ranges with the same priority together).</item>
/// <item>Every other single-material location (racks, plus virtual locations already holding this SKU + PKM).</item>
/// <item>Every other mixed-material location (FLOOR) - so a material that may use both goes to the floor only when the racks are full.</item>
/// <item>Virtual overflow, sized by the material's pallet size (the floor size for a floor-only material); the caller acquires them.</item>
/// </list>
///
/// <b>Tiers</b> within a phase: (1) top up locations already holding the exact same SKU + PKM + subtype; (2) for a SKU that
/// already has stock/reservations somewhere, consolidate into that rack first (ranked by existing concentration, then by other
/// racks in Code order), across every level; (3) the best-scoring empty location (subtype, SKU velocity, season, zone). On a
/// mixed-material location tier 3 also takes a free pallet in a location that holds other materials (those first, so floor
/// locations fill up before new ones are started).
///
/// <b>Which locations are eligible</b> comes from <see cref="StorageRules"/>: the location type must allow automatic put-away,
/// the material's storage rule (rack and floor / rack only / floor only) and highest rack level must allow the location, and
/// PKM mixing is decided by the location's type. A required preferred zone and a ground-floor-only Design Type remain hard
/// filters (a floor location counts as ground floor). A rack with a pick the picker has not submitted (GIT-OUT) is skipped; on
/// a floor location only the pallets still waiting to be picked count as occupied.
///
/// <b>Capacity</b>: racks keep Max Pallets x the Material Master pallet size, less everything in the location. Mixed locations
/// count pallets per material at each material's floor pallet size.
///
/// Within a tier, locations are ranked: zone/velocity fit (<see cref="ScoreLocation"/>), then Design Code proximity, then the
/// physical Rack -&gt; Column -&gt; Level fill sequence (a column from Level 1 upward before the next column). This is independent
/// of <see cref="PalletPosition.DistancePriority"/>, which keeps driving Pullout's FIFO picking order.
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
        var rules = await StorageRules.LoadAsync(db, [materialId], cancellationToken);
        var activeSeasonId = await GetActiveSeasonAsync(cancellationToken);
        var stockSubtypeCode = await db.LocationSubtypes
            .AsNoTracking()
            .Where(s => s.Id == stockSubtypeId)
            .Select(s => s.Code)
            .FirstOrDefaultAsync(cancellationToken) ?? "Unknown";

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

        // Hard constraint: a material that requires its preferred zone can never be placed outside it - not even to top up its
        // own existing stock or consolidate within a rack. (Otherwise PreferredZoneTypeId stays a soft ScoreLocation nudge.)
        var requiredZoneTypeId = material.RequirePreferredZone ? material.PreferredZoneTypeId : null;

        // Same kind of hard constraint for a Design Type flagged "ground floor only": never above level 1. A floor location is
        // on the ground whatever its level number.
        var groundFloorOnly = await GroundFloorRule.IsRestrictedAsync(db, material.DesignType, cancellationToken);

        var candidatePositions = await db.PalletPositions
            .Where(p => p.IsActive && p.LocationSubtypeId == stockSubtypeId && p.Rack.WarehouseId == warehouseId
                && (requiredZoneTypeId == null || p.ZoneTypeId == requiredZoneTypeId)
                && (!groundFloorOnly || p.Level == GroundFloorRule.GroundLevel || p.LocationTypeId == LocationTypeIds.Floor)
                // A virtual location is only a candidate while it holds this warehouse's overflow stock (Tier 1 top-up below);
                // a FREE one is never a candidate - it is handed out by the virtual-location service when nothing physical fits.
                && (!p.IsVirtual || p.VirtualStatus == VirtualLocationStatus.InUse)
                // GIT stock is real but only ever reachable through a deliberate manual placement, never automatic allocation.
                && p.ZoneTypeId != ZoneTypeIds.Git)
            .Include(p => p.Rack)
            .Include(p => p.StockBatches.Where(b => b.Material.IsActive))
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        // Storage rules: the material's rule and highest level, then the location type's automatic put-away switch.
        var blockedByRule = 0;
        var switchedOff = 0;
        candidatePositions.RemoveAll(p =>
        {
            if (StorageRules.IsSystemLocation(p))
            {
                return false;
            }

            if (rules.Restriction(materialId, p) is not null)
            {
                blockedByRule++;
                return true;
            }

            if (!rules.AllowsAutoPutaway(p))
            {
                switchedOff++;
                return true;
            }

            return false;
        });

        // Boxes the books no longer count but that still stand in the location until the picker submits the pick (GIT-OUT).
        // A single-material location with such a pick is not physically free: never suggested. A mixed-material location stays
        // eligible, with the waiting boxes counted as occupied pallets.
        var openPicks = await StockFlowStatus.OpenPicksAsync(db, warehouseId, cancellationToken);
        var picksByPosition = openPicks.GroupBy(p => p.PalletPositionId)
            .ToDictionary(g => g.Key, g => g.Select(p => (p.MaterialId, p.QuantityBoxes)).ToList());
        var pickPendingSkipped = candidatePositions.RemoveAll(p => picksByPosition.ContainsKey(p.Id) && !rules.IsMixed(p));

        // Pallet counting in mixed locations needs the pallet size of every material already there.
        var mixedIds = candidatePositions.Where(rules.IsMixed).Select(p => p.Id).ToHashSet();
        await rules.LoadMaterialsAsync(db,
            candidatePositions.Where(p => mixedIds.Contains(p.Id)).SelectMany(p => p.StockBatches.Select(b => b.MaterialId))
                .Concat(pendingReservations.Where(r => mixedIds.Contains(r.PalletPositionId)).Select(r => r.MaterialId))
                .Concat(openPicks.Where(p => mixedIds.Contains(p.PalletPositionId)).Select(p => p.MaterialId)),
            cancellationToken);

        var preferredGroups = await GetAopPreferredGroupsAsync(material, warehouseId, candidatePositions, cancellationToken);
        var oldestMfgMonth = await db.StockBatches
            .Where(b => b.MaterialId == materialId && b.StockSubtypeId == stockSubtypeId && b.QuantityBoxes > 0
                && b.PalletPosition.Rack.WarehouseId == warehouseId)
            .MinAsync(b => (int?)b.MfgMonth, cancellationToken);
        var racksWithSameDesignType = await GetRacksWithSameDesignTypeAsync(
            candidatePositions, pendingReservations, material, cancellationToken);
        var hasAnchor = candidatePositions.Any(p => p.StockBatches.Any(b => b.MaterialId == materialId && b.QuantityBoxes > 0))
            || pendingReservations.Any(r => r.MaterialId == materialId && r.StockSubtypeId == stockSubtypeId && r.QuantityBoxes > 0);

        var run = new Run(rules, material, stockSubtypeId, activeSeasonId, mfgMonth, oldestMfgMonth, racksWithSameDesignType,
            hasAnchor, pendingReservations, picksByPosition);
        var remaining = quantityBoxes;

        // 1. The AOP Description's mapped ranges, priority 1 first. A mapping is a preference, never a gate.
        var preferredIds = new HashSet<int>();
        foreach (var (priority, ids) in preferredGroups)
        {
            var group = candidatePositions.Where(p => ids.Contains(p.Id) && !preferredIds.Contains(p.Id)).ToList();
            preferredIds.UnionWith(ids);
            if (remaining > 0 && group.Count > 0)
            {
                remaining = run.Phase(group, remaining, priority == 1 ? "AOP-preferred range" : $"AOP-preferred range (priority {priority})");
            }
        }

        // 2. Other single-material locations (racks), then 3. other mixed-material locations (floor).
        if (remaining > 0)
        {
            remaining = run.Phase(candidatePositions.Where(p => !preferredIds.Contains(p.Id) && !mixedIds.Contains(p.Id)).ToList(), remaining, null);
        }

        if (remaining > 0)
        {
            remaining = run.Phase(candidatePositions.Where(p => !preferredIds.Contains(p.Id) && mixedIds.Contains(p.Id)).ToList(), remaining, null);
        }

        // 4. Pallets that no physical location could take go to virtual locations - one per pallet, at the material's virtual
        // pallet size. The caller acquires them (this method stays a read-only computation). A material pinned to a zone cannot
        // be placed in the Overflow zone, so it keeps failing as before.
        IReadOnlyList<decimal>? overflowChunks = null;
        if (remaining > 0 && allowVirtualOverflow && stockSubtypeId == LocationSubtypeIds.Good && requiredZoneTypeId is null)
        {
            var chunkCapacity = (decimal)rules.VirtualPalletSize(materialId);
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

        var mode = rules.ModeOf(materialId);
        var remarks = status == AllocationStatus.Fulfilled
            ? null
            : groundFloorOnly
                ? GroundFloorRule.NoEmptyGroundMessage(material.DesignType, remaining, run.DescribeGroundLocations(candidatePositions))
            : requiredZoneTypeId.HasValue
                ? $"No eligible capacity in this SKU's required zone - {remaining:0.###} box(es) could not be reserved in a matching {stockSubtypeCode} location."
            : mode == StorageMode.FloorOnly
                ? $"No floor capacity for this floor-only material - {remaining:0.###} box(es) could not be reserved in a matching {stockSubtypeCode} floor location."
                : $"Warehouse at capacity - {remaining:0.###} box(es) could not be reserved in a matching {stockSubtypeCode} location.";
        if (remarks is not null)
        {
            if (blockedByRule > 0)
            {
                remarks += $" {blockedByRule} location(s) not used: storage rule {StorageRuleFields.ModeText(mode)}"
                    + (rules.MaxRackLevelOf(materialId) is { } maxLevel ? $", racks up to {StorageRules.LevelName(maxLevel)}" : string.Empty) + ".";
            }

            if (switchedOff > 0)
            {
                remarks += $" {switchedOff} location(s) not used: their location type is switched off for automatic put-away.";
            }

            if (pickPendingSkipped > 0)
            {
                remarks += $" {pickPendingSkipped} location(s) skipped: pick pending (GIT-OUT).";
            }
        }

        return new InwardAllocationResult(status, allocated, run.Lines, remarks, overflowChunks);
    }

    /// <summary>One allocation: the loaded rules and the locations' contents, plus what this run has reserved so far.</summary>
    private sealed class Run(
        StorageRules rules,
        Material material,
        int stockSubtypeId,
        int activeSeasonId,
        int? incomingMfgMonth,
        int? oldestMfgMonth,
        HashSet<int> racksWithSameDesignType,
        bool hasAnchor,
        IReadOnlyList<PendingReservation> pendingReservations,
        Dictionary<int, List<(int MaterialId, decimal QuantityBoxes)>> picksByPosition)
    {
        private readonly int _materialId = material.Id;
        private readonly Dictionary<int, decimal> _reservedByPosition = [];
        private readonly ILookup<int, PendingReservation> _reservationsByPosition = pendingReservations.ToLookup(r => r.PalletPositionId);

        public List<InwardAllocationLine> Lines { get; } = [];

        /// <summary>Runs the three tiers over one phase's locations. <paramref name="label"/> prefixes each line's reason.</summary>
        public decimal Phase(List<PalletPosition> positions, decimal remaining, string? label)
        {
            string Reason(string reason) => label is null ? reason : $"{label} · {reason}";

            // With no PKM at all (the Pickers' "Inward without PKM" flow), there is nothing for Tier 1 (same-SKU+PKM top-up) or
            // Tier 2 (same-rack consolidation) to match against - both are skipped and every box goes to Tier 3.
            var physicalPositions = positions.Where(p => !p.IsVirtual).ToList();
            if (incomingMfgMonth is { } knownMfgMonth)
            {
                // Tier 1 also tops up this SKU+PKM's overflow pallets, exactly like a physical partial pallet - but only after
                // the physical ones (a virtual location is the last resort for new stock, not a preferred home).
                foreach (var position in positions
                    .Where(p => (HasSameSkuPkmStock(p, knownMfgMonth) || HasSameSkuPkmReservation(p.Id, knownMfgMonth))
                        && (rules.AllowsPkmMixing(p) || !HasDifferentPkmForMaterial(p, knownMfgMonth)))
                    .OrderBy(p => p.IsVirtual)
                    .ThenBy(p => ScoreLocation(p, material, activeSeasonId, incomingMfgMonth, oldestMfgMonth: null))
                    .ThenBy(p => p.Rack.Code)
                    .ThenBy(p => p.Column)
                    .ThenBy(p => p.Level))
                {
                    remaining = ReserveAtPosition(position, remaining, Reason("Same SKU + PKM top-up"));
                    if (remaining <= 0)
                    {
                        return 0;
                    }
                }

                if (hasAnchor)
                {
                    remaining = FillSameRackConsolidation(physicalPositions, knownMfgMonth, remaining, Reason("Same-rack consolidation"));
                }
            }

            foreach (var position in physicalPositions
                .Where(IsTierThreeEligible)
                .OrderBy(p => ScoreLocation(p, material, activeSeasonId, incomingMfgMonth, oldestMfgMonth))
                // On the floor, finish a location that already holds pallets before starting an empty one.
                .ThenByDescending(IsSharedMixedLocation)
                .ThenByDescending(p => racksWithSameDesignType.Contains(p.RackId))
                .ThenBy(p => p.Rack.Code)
                .ThenBy(p => p.Column)
                .ThenBy(p => p.Level))
            {
                var reason = IsSharedMixedLocation(position)
                    ? "Free pallet in a shared floor location"
                    : AllocationReason(position, material, activeSeasonId, incomingMfgMonth, oldestMfgMonth, racksWithSameDesignType.Contains(position.RackId));
                remaining = ReserveAtPosition(position, remaining, Reason(reason));
                if (remaining <= 0)
                {
                    return 0;
                }
            }

            return remaining;
        }

        /// <summary>Tier 3: an empty location, or on a mixed-material location any location with a free pallet (and, where the
        /// type does not allow PKM mixing, no other PKM of this material).</summary>
        private bool IsTierThreeEligible(PalletPosition position)
        {
            if (!rules.IsMixed(position))
            {
                // A depleted batch row (quantity 0, e.g. left behind after stock was moved out) does not make a location non-empty.
                return !position.StockBatches.Any(b => b.QuantityBoxes > 0)
                    && !_reservationsByPosition[position.Id].Any(r => r.QuantityBoxes > 0)
                    && !_reservedByPosition.ContainsKey(position.Id);
            }

            return (incomingMfgMonth is not { } mfg || rules.AllowsPkmMixing(position) || !HasDifferentPkmForMaterial(position, mfg))
                && SpareCapacity(position) > 0;
        }

        /// <summary>A mixed-material location that already holds something (stock, reservations or boxes waiting to be picked).</summary>
        private bool IsSharedMixedLocation(PalletPosition position) =>
            rules.IsMixed(position) && Contents(position).Any(c => c.Boxes > 0);

        private decimal ReserveAtPosition(PalletPosition position, decimal remaining, string reason)
        {
            var spare = SpareCapacity(position);
            if (spare <= 0 || remaining <= 0)
            {
                return remaining;
            }

            var take = Math.Min(remaining, spare);
            _reservedByPosition[position.Id] = _reservedByPosition.GetValueOrDefault(position.Id) + take;
            Lines.Add(new InwardAllocationLine(position.LocationCode, take, reason));
            return remaining - take;
        }

        /// <summary>
        /// Tier 2: for a SKU that already has stock/reservations somewhere, prefer consolidating new quantity into the rack(s)
        /// it's already concentrated in - ranked by existing quantity of this material (descending), then every other rack by
        /// Code - across every level. A single-material location must be empty or already hold this material; a mixed one only
        /// needs a free pallet.
        /// </summary>
        private decimal FillSameRackConsolidation(List<PalletPosition> candidatePositions, int knownMfgMonth, decimal remaining, string reason)
        {
            var rackQuantities = new Dictionary<int, decimal>();
            foreach (var position in candidatePositions)
            {
                var qty = position.StockBatches.Where(b => b.MaterialId == _materialId && b.QuantityBoxes > 0).Sum(b => b.QuantityBoxes);
                if (qty > 0)
                {
                    rackQuantities[position.RackId] = rackQuantities.GetValueOrDefault(position.RackId) + qty;
                }
            }

            foreach (var reservation in pendingReservations.Where(r => r.MaterialId == _materialId && r.StockSubtypeId == stockSubtypeId && r.QuantityBoxes > 0))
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
                    .Where(p => p.RackId == rackId && IsConsolidationEligible(p, knownMfgMonth))
                    .OrderBy(p => ScoreLocation(p, material, activeSeasonId, knownMfgMonth, oldestMfgMonth))
                    .ThenBy(p => p.Column)
                    .ThenBy(p => p.Level);

                foreach (var position in rackCandidates)
                {
                    if (remaining <= 0)
                    {
                        break;
                    }

                    remaining = ReserveAtPosition(position, remaining, reason);
                }
            }

            return remaining;
        }

        private bool IsConsolidationEligible(PalletPosition position, int knownMfgMonth)
        {
            if (!rules.IsMixed(position))
            {
                var hasOtherMaterialStock = position.StockBatches.Any(b => b.QuantityBoxes > 0 && b.MaterialId != _materialId);
                var hasOtherMaterialReservation = _reservationsByPosition[position.Id].Any(r => r.QuantityBoxes > 0 && r.MaterialId != _materialId);
                if (hasOtherMaterialStock || hasOtherMaterialReservation)
                {
                    return false;
                }
            }

            return rules.AllowsPkmMixing(position) || !HasDifferentPkmForMaterial(position, knownMfgMonth);
        }

        private bool HasDifferentPkmForMaterial(PalletPosition position, int knownMfgMonth) =>
            position.StockBatches.Any(b => b.QuantityBoxes > 0 && b.MaterialId == _materialId && b.MfgMonth != knownMfgMonth)
            || _reservationsByPosition[position.Id].Any(r => r.QuantityBoxes > 0 && r.MaterialId == _materialId && r.MfgMonth != knownMfgMonth);

        private bool HasSameSkuPkmStock(PalletPosition position, int mfgMonth) =>
            position.StockBatches.Any(b => b.MaterialId == _materialId && b.MfgMonth == mfgMonth && b.StockSubtypeId == stockSubtypeId && b.QuantityBoxes > 0);

        private bool HasSameSkuPkmReservation(int palletPositionId, int mfgMonth) =>
            _reservationsByPosition[palletPositionId].Any(r => r.MaterialId == _materialId && r.MfgMonth == mfgMonth && r.StockSubtypeId == stockSubtypeId && r.QuantityBoxes > 0);

        /// <summary>Everything in the location, per material: stock, other inwards' reservations, this run's reservations and,
        /// on a mixed-material location, boxes still waiting to be picked.</summary>
        private IEnumerable<(int MaterialId, decimal Boxes)> Contents(PalletPosition position)
        {
            foreach (var batch in position.StockBatches)
            {
                yield return (batch.MaterialId, batch.QuantityBoxes);
            }

            foreach (var reservation in _reservationsByPosition[position.Id])
            {
                yield return (reservation.MaterialId, reservation.QuantityBoxes);
            }

            if (_reservedByPosition.TryGetValue(position.Id, out var reserved))
            {
                yield return (_materialId, reserved);
            }

            if (rules.IsMixed(position) && picksByPosition.TryGetValue(position.Id, out var picks))
            {
                foreach (var pick in picks)
                {
                    yield return (pick.MaterialId, pick.QuantityBoxes);
                }
            }
        }

        public decimal SpareCapacity(PalletPosition position) => rules.SpareBoxes(_materialId, position, Contents(position));

        /// <summary>Why the ground-floor locations could not take more of a ground-floor-only material: of the ground locations
        /// considered, how many hold another material, how many are full, and how many are otherwise unusable.</summary>
        public string DescribeGroundLocations(List<PalletPosition> groundPositions)
        {
            if (groundPositions.Count == 0)
            {
                return "There are no active ground-floor locations available for this material in this warehouse"
                    + (material.RequirePreferredZone ? " and its required zone." : ".");
            }

            bool HoldsOther(PalletPosition p) => !rules.IsMixed(p)
                && (p.StockBatches.Any(b => b.QuantityBoxes > 0 && b.MaterialId != _materialId)
                    || _reservationsByPosition[p.Id].Any(r => r.QuantityBoxes > 0 && r.MaterialId != _materialId));

            var otherMaterial = groundPositions.Count(HoldsOther);
            var full = groundPositions.Count(p => !HoldsOther(p) && SpareCapacity(p) <= 0);
            var other = groundPositions.Count - otherMaterial - full;

            return $"Of {groundPositions.Count} ground-floor location(s): {otherMaterial} hold another material or reservation, {full} are full"
                + (other > 0 ? $", {other} cannot take it (for example a different PKM where PKM mixing is off)." : ".");
        }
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

    /// <summary>The candidate locations inside the AOP Description's active mapped ranges, grouped by priority (1 first).</summary>
    private async Task<List<(int Priority, HashSet<int> Ids)>> GetAopPreferredGroupsAsync(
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
                x.Priority,
                RackId = x.FromPalletPosition.RackId,
                FromColumn = x.FromPalletPosition.Column,
                ToColumn = x.ToPalletPosition.Column,
                FromLevel = x.FromPalletPosition.Level,
                ToLevel = x.ToPalletPosition.Level
            })
            .ToListAsync(cancellationToken);

        var groups = ranges
            .GroupBy(r => r.Priority)
            .OrderBy(g => g.Key)
            .Select(g => (Priority: g.Key, Ids: candidates
                .Where(position => g.Any(range =>
                    position.RackId == range.RackId
                    && position.Column >= range.FromColumn && position.Column <= range.ToColumn
                    && position.Level >= range.FromLevel && position.Level <= range.ToLevel))
                .Select(position => position.Id)
                .ToHashSet()))
            .Where(g => g.Ids.Count > 0)
            .ToList();

        if (ranges.Count == 0)
        {
            _log.LogInformation(
                "No active AOP location preference for AOP Description {AopDescriptionId} in warehouse {WarehouseId} (material {MaterialNumber}); using the standard put-away logic.",
                aopDescriptionId, warehouseId, material.MaterialNumber);
        }
        else if (groups.Count == 0)
        {
            _log.LogInformation(
                "AOP Description {AopDescriptionId} has {RangeCount} preference range(s) in warehouse {WarehouseId}, but none contain an eligible position for material {MaterialNumber}; using the standard put-away logic.",
                aopDescriptionId, ranges.Count, warehouseId, material.MaterialNumber);
        }

        return groups;
    }

    private sealed record PendingReservation(int PalletPositionId, int RackId, int MaterialId, int? MfgMonth, int StockSubtypeId, decimal QuantityBoxes);
}
