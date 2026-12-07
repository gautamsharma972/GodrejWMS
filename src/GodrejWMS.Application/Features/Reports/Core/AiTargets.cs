using GodrejWMS.Application.Common.Permissions;

namespace GodrejWMS.Application.Features.Reports.Core;

/// <summary>One thing the AI assistant may route a question to, and the permissions that unlock it.
/// The user needs ANY ONE of <see cref="AnyOfPermissions"/>.</summary>
public sealed record AiTarget(string Name, string Description, IReadOnlyList<string> AnyOfPermissions);

/// <summary>The single source of truth for which targets exist and who may use them. The assistant
/// builds the list it shows the model from this, filtered by the signed-in user's permissions, so a
/// target the user may not see never reaches the model - and the handler re-checks the model's choice
/// against the same list before running anything.</summary>
public static class AiTargetCatalog
{
    /// <summary>Name the model uses to refuse: nothing allowed fits, off-topic, or a bypass attempt.</summary>
    public const string Decline = "DECLINE";

    private static readonly string[] ReportsMenu = [PermissionKeys.Menu.ViewReports];

    private static readonly (string Name, string Description)[] ReportKinds =
    [
        (nameof(ReportKind.CurrentStock), "Current stock line by line: material, PKM, LOCATION and boxes. Use it for \"where is material X\" / \"which location has X\" (put the material number or words of its name in the search, e.g. HIT CIK 125) and for \"what is stored in location L\" (search the location code)."),
        (nameof(ReportKind.SkuStock), "Stock totals grouped by SKU/material (one row per SKU)."),
        (nameof(ReportKind.LocationStock), "Stock grouped by storage location (one row per location); search by location code."),
        (nameof(ReportKind.PkmStock), "Stock grouped by SKU and PKM (manufacturing month) together; search by material number or name words to see one material's PKMs."),
        (nameof(ReportKind.InwardTransactions), "Inward (GRN/goods receipt) transaction headers."),
        (nameof(ReportKind.InwardDetails), "Inward transaction line-level detail (one row per material line on a GRN)."),
        (nameof(ReportKind.InwardPutaway), "Inward requested quantity vs. quantity actually put away."),
        (nameof(ReportKind.PutawayDetails), "Put-away allocation detail: which rack location each inward line's stock went to."),
        (nameof(ReportKind.InwardExceptions), "Inward lines with a discrepancy: partially or fully failed allocation (short receipt)."),
        (nameof(ReportKind.OutwardTransactions), "Outward/pullout transaction headers."),
        (nameof(ReportKind.PickingDetails), "Picking line-level detail for pullouts (which locations stock was picked from)."),
        (nameof(ReportKind.PendingPicking), "Pullout lines still waiting to be picked."),
        (nameof(ReportKind.OutwardShortages), "Pullout lines with a shortage: partially or fully failed picking."),
        (nameof(ReportKind.MovementRegister), "The internal stock-movement register: every location-to-location / SKU move."),
        (nameof(ReportKind.LocationHistory), "Movement history filtered to one specific storage location."),
        (nameof(ReportKind.SkuHistory), "Movement history filtered to one specific SKU."),
        (nameof(ReportKind.Ledger), "The full inventory transaction audit ledger (every inward/outward/movement, combined)."),
        (nameof(ReportKind.RackStock), "Stock grouped by rack."),
        (nameof(ReportKind.ZoneStock), "Stock grouped by zone."),
        (nameof(ReportKind.Capacity), "Detailed warehouse capacity utilization, broken down by warehouse/zone/rack/level."),
        (nameof(ReportKind.AvailableLocations), "Empty / available storage locations with free capacity."),
        (nameof(ReportKind.RackLevel), "Rack and level occupancy detail.")
    ];

    public static IReadOnlyList<AiTarget> All { get; } =
    [
        .. ReportKinds.Select(r => new AiTarget(r.Name, r.Description, ReportsMenu)),
        .. AnalyticsToolCatalog.Tools.Select(t => new AiTarget(t.Name, t.Description, t.AnyOfPermissions is { Count: > 0 } ? t.AnyOfPermissions : ReportsMenu))
    ];
}
