namespace GodrejWMS.Domain.Services;

/// <summary>Works out a pallet size from the box dimensions, the pallet footprint and the Stack Norm.</summary>
public static class PalletizationCalculator
{
    /// <summary>Most boxes in one layer. The pallet is cut into two blocks of strips (a guillotine cut, along either side),
    /// each block holding the boxes in one orientation, so the two orientations can be mixed. All lengths in mm.</summary>
    public static int BoxesPerLayer(decimal palletLength, decimal palletWidth, decimal boxLength, decimal boxWidth)
    {
        if (palletLength <= 0 || palletWidth <= 0 || boxLength <= 0 || boxWidth <= 0) return 0;
        return Math.Max(
            BestCut(palletLength, palletWidth, boxLength, boxWidth),
            BestCut(palletWidth, palletLength, boxLength, boxWidth));
    }

    private static int BestCut(decimal along, decimal across, decimal boxLength, decimal boxWidth)
    {
        // k strips with the box length running "along", the rest of that side filled with the box turned.
        var perStrip = (int)Math.Floor(across / boxWidth);
        var perTurnedStrip = (int)Math.Floor(across / boxLength);
        var best = 0;
        for (var k = 0; k * boxLength <= along; k++)
        {
            best = Math.Max(best, k * perStrip + (int)Math.Floor((along - k * boxLength) / boxWidth) * perTurnedStrip);
        }

        return best;
    }

    /// <summary>Layers on a rack pallet: the Stack Norm, limited by the height allowed for the boxes.</summary>
    public static int RackLayers(int stackNorm, decimal boxHeight, decimal maxStackHeight) =>
        stackNorm <= 0 || boxHeight <= 0 ? 0 : Math.Min(stackNorm, (int)Math.Floor(maxStackHeight / boxHeight));
}
