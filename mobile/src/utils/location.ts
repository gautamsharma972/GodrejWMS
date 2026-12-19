/** Location type and pallet wording shared by the put-away, pullout and location screens. */

/** "Floor" for anything that is not a plain rack, else null (racks stay as they always looked). */
export function nonRackTypeName(locationTypeName?: string | null): string | null {
  const name = locationTypeName?.trim();
  return name && name.toLowerCase() !== "rack" ? name : null;
}

/** "1 of 3 pallets free" for a floor (mixed-material) location; null when the server did not count pallets (racks, older servers). */
export function palletsFreeText(maxPallets?: number | null, palletsUsed?: number | null): string | null {
  if (palletsUsed == null || !maxPallets) return null;
  const free = Math.max(0, maxPallets - palletsUsed);
  return `${free} of ${maxPallets} pallet${maxPallets === 1 ? "" : "s"} free`;
}

/** The type and pallets, joined for a meta line: "Floor · 1 of 3 pallets free". Empty for a rack. */
export function locationTypeMeta(locationTypeName?: string | null, maxPallets?: number | null, palletsUsed?: number | null): string {
  return [nonRackTypeName(locationTypeName), palletsFreeText(maxPallets, palletsUsed)].filter(Boolean).join(" · ");
}
