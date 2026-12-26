namespace GodrejWMS.Web.Components.Layout;

/// <summary>One entry the global topbar search can navigate to. <see cref="Roles"/> mirrors that
/// page's own <c>[Authorize(Roles = ...)]</c> attribute so the search never surfaces a page the
/// current user can't open; null means any authenticated user. <see cref="Keywords"/> are extra
/// terms (jargon, synonyms) that should also match this entry beyond its title.</summary>
public sealed record SearchCatalogEntry(string Title, string Route, string Group, string Icon, string[] Keywords, string[]? Roles = null);

/// <summary>The single source of truth for what the global search box can find - kept separate
/// from NavMenu.razor because search also needs to match keywords/roles, not just render a link.
/// Add a new page here as well as to NavMenu when either changes.</summary>
public static class AppSearchCatalog
{
    public static readonly IReadOnlyList<SearchCatalogEntry> Entries =
    [
        new("Dashboard", "", "Operate", "bi-speedometer2", ["home", "overview"]),
        new("Current Inventory", "inventory-master", "Operate", "bi-database-check", ["inventory master", "stock", "current stock", "sku stock", "pkm"]),
        new("Racks & Floor Areas", "racks", "Operate", "bi-grid-3x3-gap", ["rack", "pallet", "layout", "floor"]),
        new("Floor Map", "floor-map", "Operate", "bi-grid", ["floor", "map", "zone", "pallet", "2d"]),
        new("Warehouse Heatmap", "heatmap", "Operate", "bi-thermometer-half", ["heatmap", "heat", "map", "fill", "activity", "utilisation", "utilization"]),
        new("Warehouse 3D", "warehouse-3d", "Operate", "bi-box", ["3d", "three", "model", "walk", "simulate", "level", "rack", "pallet", "warehouse"]),
        new("Location Master", "locations", "Operate", "bi-geo-alt", ["location", "bin", "position", "pallet position"]),
        new("Brand Picker Mapping", "brand-pickers", "Operate", "bi-person-lines-fill", ["brand", "picker", "mapping", "my list", "assign"]),
        new("Generate Location Barcode", "location-barcodes", "Operate", "bi-upc-scan", ["barcode", "qr", "label", "print location"]),
        new("Material Master", "materials", "Operate", "bi-boxes", ["materials", "material", "sku", "product"]),

        new("Design Types", "design-types", "Master Data", "bi-tags", ["design"]),
        new("Brand Master", "brands", "Master Data", "bi-bookmark", ["brand", "brand code"]),
        new("AOP Description Master", "aop-descriptions", "Master Data", "bi-card-text", ["aop", "aop code"]),
        new("AOP Description Location Preferences", "brand-location-preferences", "Master Data", "bi-signpost-split", ["aop location", "aop description location", "putaway preference", "location mapping", "brand location"]),
        new("Season Mapping", "season-mapping", "Master Data", "bi-calendar-range", ["season", "month"]),
        new("Location Subtypes", "location-subtypes", "Master Data", "bi-tags", ["good", "damage", "expire", "hold"]),
        new("SKU Movement Types", "sku-movement-types", "Master Data", "bi-speedometer2", ["velocity", "fast moving", "slow moving"]),
        new("Zone Types", "zone-types", "Master Data", "bi-bullseye", ["zone", "fast", "reserve", "seasonal", "dispatch"]),
        new("Location Types", "location-types", "Master Data", "bi-diagram-3", ["rack", "floor", "yard"]),
        new("Seasons", "seasons", "Master Data", "bi-cloud-sun", ["rainy", "summer", "winter"]),
        new("Audit Trail", "audit-trail", "Master Data", "bi-clipboard-data", ["log", "activity", "history"], ["Superadmin", "Supervisor", "Office Staff"]),

        new("Pending Inward", "pending-inward", "Transactions", "bi-truck", ["pending", "initiate unloading", "truck", "draft grn"], ["Superadmin", "Supervisor", "Head Supervisor", "Floor Supervisor", "Logistic Manager", "Pickers"]),
        new("Inward Entry", "inward", "Transactions", "bi-pencil-square", ["grn", "goods receipt", "receive", "receiving"], ["Superadmin", "Office Staff", "Supervisor"]),
        new("Inward History", "inward/history", "Transactions", "bi-clock-history", ["grn history"], ["Superadmin", "Office Staff", "Supervisor"]),
        new("Pending Pull-out", "pending-pullout", "Transactions", "bi-truck-flatbed", ["pending", "initiate loading", "draft pullout"], ["Superadmin", "Supervisor", "Head Supervisor", "Floor Supervisor", "Logistic Manager", "Pickers", "Office Staff"]),
        new("Pullout Entry", "pullout", "Transactions", "bi-pencil-square", ["outward", "pick", "picking", "dispatch"], ["Superadmin", "Office Staff", "Supervisor"]),
        new("Pullout History", "pullout/history", "Transactions", "bi-clock-history", ["outward history"], ["Superadmin", "Office Staff", "Supervisor"]),
        new("Move by Location", "inventory-movement/by-location", "Transactions", "bi-geo-alt", ["relocate", "transfer", "movement"], ["Superadmin", "Supervisor", "Office Staff"]),
        new("Move by SKU", "inventory-movement/by-sku", "Transactions", "bi-upc-scan", ["relocate", "transfer", "movement"], ["Superadmin", "Supervisor", "Office Staff"]),
        new("Movement History", "inventory-movement/history", "Transactions", "bi-clock-history", ["relocation history"], ["Superadmin", "Supervisor", "Office Staff"]),

        new("Operational Reports", "reports/operations", "Reports", "bi-table", ["report"], ["Superadmin", "Supervisor", "Office Staff"]),
        new("Inward Reports", "reports/inward", "Reports", "bi-box-arrow-in-down", ["grn report", "putaway", "rejection", "turnaround"], ["Superadmin", "Supervisor", "Office Staff"]),
        new("Pullout Reports", "reports/pullout", "Reports", "bi-box-arrow-up", ["shortage", "fifo", "picking report"], ["Superadmin", "Supervisor", "Office Staff"]),
        new("Inventory Reports", "reports/inventory", "Reports", "bi-bar-chart", ["aging", "valuation", "capacity", "slow moving"], ["Superadmin", "Supervisor", "Office Staff"]),
        new("Material Stock Report", "reports/material-stock", "Reports", "bi-box-seam", ["material code", "material description", "pkm", "mrp", "box quantity", "stock report"], ["Superadmin", "Supervisor", "Office Staff"]),
        new("Movement Reports", "reports/movement", "Reports", "bi-arrow-left-right", ["churn", "reasons"], ["Superadmin", "Supervisor", "Office Staff"]),
        new("Knowledge Base", "knowledge-base", "Help", "bi-journal-text", ["help", "faq", "guide", "documentation", "manual", "product information", "glossary"])
    ];

    public static bool IsVisibleTo(SearchCatalogEntry entry, IReadOnlyCollection<string> roles) =>
        entry.Roles is null || entry.Roles.Any(roles.Contains);
}
