using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.StockMaster;
using GodrejWMS.Domain.Entities;

namespace GodrejWMS.Application.Common;

/// <summary>Boxes of one material and PKM already in a location: book stock, an unconfirmed reservation or boxes waiting to be picked.</summary>
public sealed record LocationContent(int MaterialId, int? MfgMonth, decimal Boxes);

/// <summary>
/// The checks every screen that puts stock into a location makes by hand (change put-away location / rack / split, put-away import,
/// confirmation, change options, relocation, Add Stock, stock import, moves, material conversion), so they all agree with the put-away
/// engine (<see cref="StorageRules"/>):
/// <list type="bullet">
/// <item><b>Mixing</b>: a single-material location (rack) takes one material; a mixed-material location (floor) takes several. A second PKM
/// of the same material is allowed only when the location's type allows PKM mixing. These are physical limits: nobody overrides them.</item>
/// <item><b>Storage rule</b> (floor only, rack only, highest rack level): a manual choice that breaks it is blocked, unless the user holds
/// <see cref="Permissions.PermissionKeys.Inward.OverrideGroundFloor"/> (supervisors), the same pattern as the ground-floor rule.</item>
/// <item><b>Capacity</b>: <see cref="StorageRules.SpareBoxes"/> - racks keep the historic Max Pallets x pallet size, floors count pallets.</item>
/// </list>
/// </summary>
public static class StorageGuard
{
    /// <summary>Why the material and PKM may not join these contents, or null. Contents with no boxes are ignored.</summary>
    public static string? MixingProblem(StorageRules rules, PalletPosition position, int materialId, int? mfgMonth, IEnumerable<LocationContent> contents)
    {
        var items = contents.Where(c => c.Boxes > 0).ToList();
        if (!rules.IsMixed(position) && items.Any(c => c.MaterialId != materialId))
        {
            return $"Location {position.LocationCode} already holds a different material.";
        }

        if (!rules.AllowsPkmMixing(position) && items.Any(c => c.MaterialId == materialId && c.MfgMonth != mfgMonth))
        {
            return $"Location {position.LocationCode} already holds a different PKM and its location type ({rules.TypeOf(position).Code}) does not allow PKM mixing.";
        }

        return null;
    }

    /// <summary>Boxes of the material the location can still take beside these contents.</summary>
    public static decimal SpareBoxes(StorageRules rules, PalletPosition position, int materialId, IEnumerable<LocationContent> contents) =>
        rules.SpareBoxes(materialId, position, contents.Where(c => c.Boxes > 0).Select(c => (c.MaterialId, c.Boxes)));

    /// <summary>For warnings after stock is recorded where it physically is: null when a floor (mixed) location still fits its pallets,
    /// else a short text. Single-material locations keep their historic box-based warnings at the call site.</summary>
    public static string? MixedOverfullText(StorageRules rules, PalletPosition position, IEnumerable<LocationContent> contents)
    {
        var used = rules.PalletsUsed(position, contents.Where(c => c.Boxes > 0).Select(c => (c.MaterialId, c.Boxes)));
        return used > position.MaxPallets
            ? $"{position.LocationCode} now uses {used} pallet(s), more than its {position.MaxPallets} (pallets counted per material at its floor pallet size)."
            : null;
    }

    /// <summary>Throws when the material's storage rule forbids the location, unless the user may override it (supervisors).
    /// The reason the manual change already asks for is the audit trail.</summary>
    public static async Task EnsureRuleAllowsAsync(
        StorageRules rules, IPermissionService? permissions, int materialId, PalletPosition position, CancellationToken cancellationToken,
        string? rowPrefix = null)
    {
        var problem = rules.Restriction(materialId, position);
        if (problem is null || await GroundFloorRule.CanOverrideAsync(permissions, cancellationToken))
        {
            return;
        }

        throw new InvalidOperationException(rowPrefix + problem + " A supervisor can override this.");
    }

    /// <summary>Boxes waiting to be picked (GIT-OUT) in mixed-material locations, by location: still standing there, so they take pallets.
    /// Single-material locations are left out, as before (the books are what their capacity is checked against).</summary>
    public static async Task<Dictionary<int, List<LocationContent>>> WaitingPicksAsync(
        IApplicationDbContext db, StorageRules rules, IEnumerable<PalletPosition> positions, CancellationToken cancellationToken)
    {
        var mixed = positions.Where(rules.IsMixed).Select(p => p.Id).ToHashSet();
        if (mixed.Count == 0)
        {
            return [];
        }

        var picks = await StockFlowStatus.OpenPicksAsync(db, null, cancellationToken);
        return picks.Where(p => mixed.Contains(p.PalletPositionId))
            .GroupBy(p => p.PalletPositionId)
            .ToDictionary(g => g.Key, g => g.Select(p => new LocationContent(p.MaterialId, p.MfgMonth, p.QuantityBoxes)).ToList());
    }

    /// <summary>Loads the storage rules of the materials found in the contents (needed to count pallets in a mixed location).</summary>
    public static Task LoadContentMaterialsAsync(IApplicationDbContext db, StorageRules rules, IEnumerable<LocationContent> contents, CancellationToken cancellationToken) =>
        rules.LoadMaterialsAsync(db, contents.Select(c => c.MaterialId), cancellationToken);
}
