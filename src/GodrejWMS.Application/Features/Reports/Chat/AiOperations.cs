using GodrejWMS.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>The kinds of change Ask Nexa can make. A Platform Admin can switch each kind off for the organization (priced separately);
/// a switched-off kind is neither offered to the model nor accepted when a saved plan is confirmed. Reading and reports are not affected.</summary>
public static class AiOperations
{
    public const string Inventory = "inventory";
    public const string CycleCount = "cycle_count";
    public const string Inward = "inward";
    public const string Outward = "outward";
    public const string Materials = "materials";
    public const string Masters = "masters";

    public static readonly IReadOnlyList<(string Key, string Label, string Help)> All =
    [
        (Inventory, "Inventory adjustments", "Stock adjustments and corrections (SKU, PKM, quantity), adding stock records, moving stock."),
        (CycleCount, "Cycle count", "Schedule, start, extend, shorten, close and drop cycle counts."),
        (Inward, "Inward order creation", "Create, reject, fix and confirm inward (GRN) orders, and inward Excel uploads."),
        (Outward, "Outward order creation", "Create, reject and confirm pullout orders, and pullout Excel uploads."),
        (Materials, "Material creation", "Create and update materials, and material Excel uploads."),
        (Masters, "Master entries", "Brands, AOPs, design types, seasons, movement types, regions, states, cities, plants, zones, locations and similar masters."),
    ];

    public static bool IsKnown(string key) => All.Any(o => o.Key == key);

    /// <summary>The kind of change a plan step belongs to; null for steps that are always available (e.g. scheduled reports).</summary>
    public static string? OfStep(string type)
    {
        if (type.StartsWith("create_material", StringComparison.Ordinal) || type == "update_material") return Materials;
        if (type.Contains("cycle_count", StringComparison.Ordinal)) return CycleCount;
        if (type.Contains("inventory_adjustment", StringComparison.Ordinal) || type is "add_stock_record" or "move_stock") return Inventory;
        if (type.Contains("pullout", StringComparison.Ordinal)) return Outward;
        if (type.Contains("inward", StringComparison.Ordinal) || type == "change_putaway_location") return Inward;
        if (type.StartsWith("create_", StringComparison.Ordinal) || type.StartsWith("update_", StringComparison.Ordinal)) return Masters;
        return null;
    }

    public static string? OfImport(AiImportKind kind) => kind switch
    {
        AiImportKind.InwardPkm or AiImportKind.InwardNoPkm => Inward,
        AiImportKind.Pullout => Outward,
        AiImportKind.Materials => Materials,
        _ => null,
    };

    public static string[] Parse(string? stored) =>
        (stored ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(IsKnown).Distinct().ToArray();

    public static async Task<HashSet<string>> DisabledAsync(IApplicationDbContext? db, CancellationToken ct)
    {
        if (db is null) return [];
        var stored = await db.OrganizationSettings.AsNoTracking().Select(s => s.AiDisabledOperations).FirstOrDefaultAsync(ct);
        return [.. Parse(stored)];
    }
}
