using GodrejWMS.Domain.Entities;

namespace GodrejWMS.Domain.Services;

/// <summary>
/// Single source of truth for "how many boxes of a given Material can a PalletPosition
/// physically hold" — shared by the put-away engine and the manual re-route features so the
/// formula never drifts between call sites. A location's capacity is driven entirely by which
/// material occupies it (a position only ever holds one material at a time): MaxPallets x that
/// material's own PalletCapacityBoxes ("Pallet Size" in Material Master) — there is no
/// location-level box-capacity override.
/// </summary>
public static class PalletCapacityCalculator
{
    public static decimal EffectiveCapacityBoxes(int maxPallets, int palletCapacityBoxes) =>
        maxPallets * palletCapacityBoxes;

    /// <summary>A location that holds several materials (left-over stock loaded through the Inventory Master upload) is
    /// only as roomy as its smallest pallet: Max Pallets x the minimum Pallet Size of the materials kept there.</summary>
    public static decimal EffectiveCapacityBoxes(int maxPallets, IEnumerable<int> palletCapacityBoxes) =>
        EffectiveCapacityBoxes(maxPallets, palletCapacityBoxes.Min());

    public static decimal EffectiveCapacityBoxes(PalletPosition position, Material material) =>
        EffectiveCapacityBoxes(position.MaxPallets, material.PalletCapacityBoxes);

    /// <summary>Pallets one material occupies in a mixed-material location (FLOOR): its boxes divided by its pallet size, rounded
    /// up. Different PKMs of the same material share pallets, so the boxes are the material's total in the location.</summary>
    public static int PalletsFor(decimal boxes, int palletCapacityBoxes) =>
        boxes <= 0 ? 0 : palletCapacityBoxes <= 0 ? int.MaxValue : (int)Math.Ceiling(boxes / palletCapacityBoxes);

    /// <summary>Boxes of one material a mixed-material location can still take: the pallets the other materials leave free, at
    /// this material's pallet size, less what this material already holds there (its part-used last pallet is filled first).
    /// Example: 3 pallets, another material on 2, this material 10 boxes at 40 per pallet - 1 x 40 - 10 = 30 more.</summary>
    public static decimal MixedSpareBoxes(int maxPallets, int palletsUsedByOthers, decimal ownBoxes, int ownPalletCapacityBoxes) =>
        Math.Max(0m, (decimal)(maxPallets - palletsUsedByOthers) * ownPalletCapacityBoxes - Math.Max(0m, ownBoxes));
}
