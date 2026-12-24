using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout;

/// <summary>The outcome of checking a location for boxes the picker moves there: <see cref="Error"/> is a hard refusal (no such
/// location, the same location, inactive, another warehouse, not a good-stock location); <see cref="Warning"/> is a storage rule the
/// move goes against (over capacity, another material or PKM, the material's level / floor / rack rule) - the picker may still move
/// the boxes there by submitting again with a reason, because they are already standing in front of the location.</summary>
public sealed record RelocationCheck(string? Error, string? Warning)
{
    public static readonly RelocationCheck Ok = new(null, null);
}

/// <summary>Rules for putting boxes into a location the Picker chose (the remainder after a partial pick, a corrected pick source).</summary>
internal static class RelocationRules
{
    /// <summary>Checks <paramref name="quantityBoxes"/> of the material going to <paramref name="destination"/>. Hard errors: the
    /// destination must exist, not be the source, be active, belong to the same warehouse and be a good-stock location. Everything about
    /// storage is a warning: the material's storage rule (floor only, rack only, highest level), the pallet-size room (Max Pallets x the
    /// smallest pallet size kept there; a floor location counts pallets per material, including boxes still waiting to be picked), another
    /// material on a location that keeps one material, and another PKM where the location type does not allow PKM mixing. Only boxes
    /// physically there count: a GIT-IN put-away (vehicle not unloaded yet) is a plan the supervisor may still change.</summary>
    public static async Task<RelocationCheck> CheckDestinationAsync(
        IApplicationDbContext db, PalletPosition? destination, int materialId, int mfgMonth, int sourcePalletPositionId, int warehouseId,
        decimal quantityBoxes, CancellationToken cancellationToken)
    {
        if (destination is null)
        {
            return new("The destination location was not found.", null);
        }

        if (destination.Id == sourcePalletPositionId)
        {
            return new("The destination must be a different location from the one the stock is in.", null);
        }

        if (!destination.IsActive)
        {
            return new($"Location {destination.LocationCode} is not active.", null);
        }

        var destinationWarehouseId = destination.Rack?.WarehouseId
            ?? await db.Racks.AsNoTracking().Where(r => r.Id == destination.RackId).Select(r => r.WarehouseId).FirstAsync(cancellationToken);
        if (destinationWarehouseId != warehouseId)
        {
            return new($"Location {destination.LocationCode} belongs to a different warehouse.", null);
        }

        if (destination.LocationSubtypeId != LocationSubtypeIds.Good)
        {
            return new($"Location {destination.LocationCode} is not a good-stock location.", null);
        }

        var warnings = new List<string>();
        var rules = await StorageRules.LoadAsync(db, [materialId], cancellationToken);
        if (rules.Restriction(materialId, destination) is { } restriction)
        {
            warnings.Add(restriction);
        }

        var contents = await db.StockBatches.AsNoTracking()
            .Where(b => b.PalletPositionId == destination.Id && b.QuantityBoxes > 0 && b.Material.IsActive)
            .Select(b => new { b.MaterialId, b.MfgMonth, b.QuantityBoxes, b.Material.PalletCapacityBoxes, b.Material.MaterialNumber })
            .ToListAsync(cancellationToken);

        if (rules.IsMixed(destination))
        {
            if (await MixedRoomWarningAsync(db, rules, destination, materialId, quantityBoxes, cancellationToken) is { } room)
            {
                warnings.Add(room);
            }
        }
        else
        {
            var others = contents.Where(c => c.MaterialId != materialId).Select(c => c.MaterialNumber).Distinct().ToList();
            if (others.Count > 0)
            {
                warnings.Add($"Location {destination.LocationCode} already holds another material ({string.Join(", ", others)}).");
            }

            var incomingPalletSize = await db.Materials.AsNoTracking()
                .Where(m => m.Id == materialId).Select(m => m.PalletCapacityBoxes).FirstAsync(cancellationToken);
            var capacity = PalletCapacityCalculator.EffectiveCapacityBoxes(
                destination.MaxPallets, contents.Select(h => h.PalletCapacityBoxes).Append(incomingPalletSize));
            var occupied = contents.Sum(h => h.QuantityBoxes);
            if (occupied + quantityBoxes > capacity)
            {
                warnings.Add($"Location {destination.LocationCode} holds {occupied:0.###} of its {capacity:0.###}-box capacity; " +
                             $"{quantityBoxes:0.###} more make it {occupied + quantityBoxes:0.###} (over capacity).");
            }
        }

        if (!rules.AllowsPkmMixing(destination)
            && contents.Any(c => c.MaterialId == materialId && c.MfgMonth != mfgMonth))
        {
            warnings.Add($"Location {destination.LocationCode} already holds this material with another PKM.");
        }

        return warnings.Count == 0 ? RelocationCheck.Ok : new(null, string.Join(" ", warnings));
    }

    private static async Task<string?> MixedRoomWarningAsync(
        IApplicationDbContext db, StorageRules rules, PalletPosition destination, int materialId, decimal quantityBoxes, CancellationToken cancellationToken)
    {
        var contents = await db.StockBatches.AsNoTracking()
            .Where(b => b.PalletPositionId == destination.Id && b.QuantityBoxes > 0 && b.Material.IsActive)
            .Select(b => new LocationContent(b.MaterialId, b.MfgMonth, b.QuantityBoxes))
            .ToListAsync(cancellationToken);
        if ((await StorageGuard.WaitingPicksAsync(db, rules, [destination], cancellationToken)).TryGetValue(destination.Id, out var waiting))
        {
            contents.AddRange(waiting);
        }

        await StorageGuard.LoadContentMaterialsAsync(db, rules, contents, cancellationToken);
        var spare = StorageGuard.SpareBoxes(rules, destination, materialId, contents);
        return quantityBoxes > spare
            ? $"Location {destination.LocationCode} has room for {Math.Max(0, spare):0.###} more box(es) of this material " +
              $"({rules.PalletsUsed(destination, contents.Select(c => (c.MaterialId, c.Boxes)))} of {destination.MaxPallets} pallet(s) in use) (over capacity)."
            : null;
    }
}
