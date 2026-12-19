using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.StockMaster;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Common;

/// <summary>What stands in a location: book stock, an open (unconfirmed) reservation, or boxes waiting to be picked (GIT-OUT, no longer
/// in the books).</summary>
public enum LocationItemKind
{
    Stock,
    Reserved,
    WaitingPick
}

/// <summary>One material + PKM in a location, with the material shown by its number and description.</summary>
public sealed record LocationItem(
    int PalletPositionId, int MaterialId, long MaterialNumber, string MaterialDescription, int? MfgMonth, decimal Boxes, LocationItemKind Kind);

/// <summary>How full a location is. A floor (mixed-material) location is measured in pallets, counted per material at its own pallet
/// size, boxes waiting to be picked included - exactly as put-away counts them. A rack is measured in boxes against Max Pallets x the
/// smallest pallet size of the materials in it (as the rack map always showed); its pallets are those boxes divided by that size.</summary>
public sealed record PositionFill(bool IsMixed, int MaxPallets, int PalletsUsed, decimal Boxes, decimal? CapacityBoxes, decimal FillPercent)
{
    public int PalletsFree => Math.Max(0, MaxPallets - PalletsUsed);

    public bool IsEmpty => Boxes <= 0 && PalletsUsed == 0;

    public bool IsFull => FillPercent >= 100m;

    public bool IsOver => FillPercent > 100m;
}

/// <summary>
/// Loads, once, everything needed to describe how full locations are (stock, open reservations, waiting picks, GIT-IN and GIT-OUT
/// references, storage rules). Used by the Floor Map, the Warehouse Heatmap and the reports, so they always agree with put-away.
/// </summary>
public sealed class LocationFill
{
    private readonly ILookup<int, LocationItem> _items;

    private LocationFill(StorageRules rules, ILookup<int, LocationItem> items, Dictionary<int, IReadOnlyList<string>> gitIn,
        Dictionary<int, IReadOnlyList<string>> gitOut)
    {
        Rules = rules;
        _items = items;
        GitInReferences = gitIn;
        GitOutReferences = gitOut;
    }

    public StorageRules Rules { get; }

    /// <summary>GRNs whose put-away into the location the picker has not submitted yet (GIT-IN), by location.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<string>> GitInReferences { get; }

    /// <summary>Pullouts whose picks from the location are still waiting (GIT-OUT), by location.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<string>> GitOutReferences { get; }

    /// <summary>Loads the warehouse's locations (or all warehouses when null). Deactivated materials are left out, as on the rack map.</summary>
    /// <param name="positionIds">Only these locations (for a single-location lookup); null loads the whole warehouse.</param>
    public static async Task<LocationFill> LoadAsync(
        IApplicationDbContext db, int? warehouseId, CancellationToken cancellationToken, IReadOnlyCollection<int>? positionIds = null)
    {
        var stockQuery = db.StockBatches.AsNoTracking().Where(b => b.QuantityBoxes > 0 && b.Material.IsActive);
        var reservationQuery = db.InwardPutaways.AsNoTracking().Where(p => !p.IsConfirmed && p.QuantityBoxes > 0
            && p.ExcludedLocation == null && p.InwardTransactionLine.Material.IsActive && !p.InwardTransactionLine.InwardTransaction.IsRejected);
        if (warehouseId is { } wh)
        {
            stockQuery = stockQuery.Where(b => b.PalletPosition.Rack.WarehouseId == wh);
            reservationQuery = reservationQuery.Where(p => p.PalletPosition.Rack.WarehouseId == wh);
        }

        if (positionIds is not null)
        {
            stockQuery = stockQuery.Where(b => positionIds.Contains(b.PalletPositionId));
            reservationQuery = reservationQuery.Where(p => positionIds.Contains(p.PalletPositionId));
        }

        var raw = (await stockQuery.Select(b => new { b.PalletPositionId, b.MaterialId, Mfg = (int?)b.MfgMonth, b.QuantityBoxes }).ToListAsync(cancellationToken))
            .Select(r => (r.PalletPositionId, r.MaterialId, r.Mfg, r.QuantityBoxes, Kind: LocationItemKind.Stock))
            .Concat((await reservationQuery
                    .Select(p => new { p.PalletPositionId, p.InwardTransactionLine.MaterialId, p.InwardTransactionLine.MfgMonth, p.QuantityBoxes })
                    .ToListAsync(cancellationToken))
                .Select(r => (r.PalletPositionId, r.MaterialId, Mfg: r.MfgMonth, r.QuantityBoxes, Kind: LocationItemKind.Reserved)))
            .Concat((await StockFlowStatus.OpenPicksAsync(db, warehouseId, cancellationToken))
                .Where(p => positionIds is null || positionIds.Contains(p.PalletPositionId))
                .Select(p => (p.PalletPositionId, p.MaterialId, Mfg: (int?)p.MfgMonth, p.QuantityBoxes, Kind: LocationItemKind.WaitingPick)))
            .ToList();

        var materialIds = raw.Select(r => r.MaterialId).Distinct().ToList();
        var materials = await db.Materials.AsNoTracking().Where(m => materialIds.Contains(m.Id))
            .Select(m => new { m.Id, m.MaterialNumber, m.Description })
            .ToDictionaryAsync(m => m.Id, cancellationToken);
        var rules = await StorageRules.LoadAsync(db, materialIds, cancellationToken);
        var items = raw
            .Where(r => materials.ContainsKey(r.MaterialId))
            .Select(r => new LocationItem(r.PalletPositionId, r.MaterialId, materials[r.MaterialId].MaterialNumber, materials[r.MaterialId].Description,
                r.Mfg, r.QuantityBoxes, r.Kind))
            .ToLookup(i => i.PalletPositionId);

        var gitIn = (await StockFlowStatus.PendingPutawaysAsync(db, warehouseId, cancellationToken))
            .GroupBy(p => p.PalletPositionId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(p => p.ReferenceNumber).Distinct().Order().ToList());
        var gitOut = await StockFlowStatus.PickPendingPositionsAsync(db, warehouseId, cancellationToken);
        return new LocationFill(rules, items, gitIn, gitOut);
    }

    /// <summary>The fill of every floor (mixed-material) location, by location id - for reports that compute racks their own way and
    /// only need the floor rows replaced. Empty when there are no floor locations (no extra queries beyond the location types).</summary>
    /// <param name="warehouseId">Limit to one warehouse; null for all.</param>
    /// <param name="positionIds">Limit to these locations; null for all.</param>
    public static async Task<Dictionary<int, PositionFill>> FloorFillsAsync(
        IApplicationDbContext db, int? warehouseId, CancellationToken cancellationToken, IReadOnlyCollection<int>? positionIds = null)
    {
        var mixedTypeIds = await db.LocationTypes.AsNoTracking().Where(t => t.AllowMixedMaterials).Select(t => t.Id).ToListAsync(cancellationToken);
        if (mixedTypeIds.Count == 0)
        {
            return [];
        }

        var query = db.PalletPositions.AsNoTracking()
            .Where(p => mixedTypeIds.Contains(p.LocationTypeId) && !p.IsVirtual && p.ZoneTypeId != ZoneTypeIds.Git);
        if (warehouseId is { } wh)
        {
            query = query.Where(p => p.Rack.WarehouseId == wh);
        }

        if (positionIds is not null)
        {
            query = query.Where(p => positionIds.Contains(p.Id));
        }

        var floor = await query.ToListAsync(cancellationToken);
        if (floor.Count == 0)
        {
            return [];
        }

        var fill = await LoadAsync(db, warehouseId, cancellationToken, floor.Select(p => p.Id).ToList());
        return floor.ToDictionary(p => p.Id, fill.FillOf);
    }

    /// <summary>Everything standing in the location.</summary>
    public IReadOnlyList<LocationItem> ItemsAt(int palletPositionId) => _items[palletPositionId].ToList();

    public PositionFill FillOf(PalletPosition position)
    {
        var items = _items[position.Id].ToList();
        if (Rules.IsMixed(position))
        {
            var used = Rules.PalletsUsed(position, items.Select(i => (i.MaterialId, i.Boxes)));
            var percent = position.MaxPallets > 0 ? 100m * used / position.MaxPallets : used > 0 ? 100m : 0m;
            return new PositionFill(true, position.MaxPallets, used, items.Sum(i => i.Boxes), FloorCapacityBoxes(position, items, used), percent);
        }

        // Racks: book stock and open reservations, as the rack map always showed (waiting picks are already out of the books).
        var booked = items.Where(i => i.Kind != LocationItemKind.WaitingPick).ToList();
        var boxes = booked.Sum(i => i.Boxes);
        var sizes = booked.Select(i => Rules.PalletSize(i.MaterialId, position)).Where(s => s > 0).ToList();
        if (sizes.Count == 0)
        {
            return new PositionFill(false, position.MaxPallets, 0, boxes, null, 0m);
        }

        var capacity = PalletCapacityCalculator.EffectiveCapacityBoxes(position.MaxPallets, sizes);
        var pallets = PalletCapacityCalculator.PalletsFor(boxes, sizes.Min());
        return new PositionFill(false, position.MaxPallets, pallets, boxes, capacity, capacity > 0 ? 100m * boxes / capacity : 0m);
    }

    /// <summary>A box figure for a floor location, for reports that show boxes: what its used pallets hold at each material's own pallet
    /// size, plus its free pallets at the smallest pallet size present. Null for an empty location (no pallet size to go by), as for
    /// an empty rack.</summary>
    private decimal? FloorCapacityBoxes(PalletPosition position, IReadOnlyList<LocationItem> items, int palletsUsed)
    {
        var byMaterial = items.GroupBy(i => i.MaterialId)
            .Select(g => (Size: Rules.PalletSize(g.Key, position), Boxes: g.Sum(i => i.Boxes)))
            .Where(m => m.Size > 0 && m.Boxes > 0)
            .ToList();
        if (byMaterial.Count == 0)
        {
            return null;
        }

        var usedCapacity = byMaterial.Sum(m => (decimal)PalletCapacityCalculator.PalletsFor(m.Boxes, m.Size) * m.Size);
        return usedCapacity + (decimal)Math.Max(0, position.MaxPallets - palletsUsed) * byMaterial.Min(m => m.Size);
    }

    /// <summary>The pallets of a floor location, one entry per pallet, in material order (each material's boxes split over its pallets,
    /// the last one part-used). Racks return an empty list.</summary>
    public IReadOnlyList<LocationPallet> PalletsOf(PalletPosition position)
    {
        if (!Rules.IsMixed(position))
        {
            return [];
        }

        var pallets = new List<LocationPallet>();
        foreach (var material in _items[position.Id].GroupBy(i => i.MaterialId).OrderBy(g => g.First().MaterialNumber))
        {
            var size = Rules.PalletSize(material.Key, position);
            var boxes = material.Sum(i => i.Boxes);
            var count = PalletCapacityCalculator.PalletsFor(boxes, size);
            var first = material.First();
            var pkms = string.Join(", ", material.Where(i => i.MfgMonth is not null).Select(i => i.MfgMonth!.Value).Distinct().Order().Select(MfgMonthParser.Format));
            var waiting = material.Where(i => i.Kind == LocationItemKind.WaitingPick).Sum(i => i.Boxes);
            for (var n = 0; n < count; n++)
            {
                var inPallet = Math.Min(size, boxes - (decimal)n * size);
                pallets.Add(new LocationPallet(first.MaterialId, first.MaterialNumber, first.MaterialDescription, pkms, inPallet, size, waiting > 0));
            }
        }

        return pallets;
    }
}

/// <summary>One pallet of a floor location: its material, PKMs, boxes and the material's pallet size there.</summary>
public sealed record LocationPallet(int MaterialId, long MaterialNumber, string MaterialDescription, string Pkms, decimal Boxes, int PalletSize, bool HasWaitingPick);
