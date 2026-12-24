namespace GodrejWMS.Application.Common;

/// <summary>Settings ("Palletization" section) used to work out the pallet size of materials loaded without one. Lengths in mm.</summary>
public sealed class PalletizationOptions
{
    public decimal PalletLengthMm { get; set; } = 1200;
    public decimal PalletWidthMm { get; set; } = 1000;

    /// <summary>Height available for boxes on a rack pallet. The pallet base is not deducted from it.</summary>
    public decimal RackStackHeightMm { get; set; } = 1520;

    /// <summary>Used when the box dimensions do not allow a calculation.</summary>
    public int FallbackPalletSizeBoxes { get; set; } = 40;

    /// <summary>Stack Norm given to a material, new or existing, when the upload has none (blank or 0) for it.</summary>
    public int DefaultStackNorm { get; set; } = 7;
}
