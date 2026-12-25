using System.Reflection;
using System.Text.RegularExpressions;
using GodrejWMS.Application.Common.Models;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.ActivityLogs.Dtos;
using GodrejWMS.Application.Features.ActivityLogs.Queries;
using GodrejWMS.Application.Features.Brands.Dtos;
using GodrejWMS.Application.Features.CycleCount;
using GodrejWMS.Application.Features.CycleCount.Queries;
using GodrejWMS.Application.Features.Materials.Dtos;
using GodrejWMS.Application.Features.Materials.Queries;
using GodrejWMS.Application.Features.InventoryAdjustments.Dtos;
using GodrejWMS.Application.Features.InventoryAdjustments.Queries;
using GodrejWMS.Application.Features.InventoryMovement.Dtos;
using GodrejWMS.Application.Features.InventoryMovement.Queries;
using GodrejWMS.Application.Features.MaterialConversions.Queries;
using GodrejWMS.Application.Features.Cities.Queries;
using GodrejWMS.Application.Features.States.Queries;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.MaterialConversions.Dtos;
using GodrejWMS.Application.Features.Productivity;
using GodrejWMS.Application.Features.Reports.Scheduled;
using GodrejWMS.Application.Features.Racks.Dtos;
using GodrejWMS.Application.Features.Racks.Queries;
using GodrejWMS.Application.Features.StockMaster.Dtos;
using GodrejWMS.Application.Features.Inward.Dtos;
using GodrejWMS.Application.Features.Inward.Queries;
using GodrejWMS.Application.Features.Pullout.Dtos;
using GodrejWMS.Application.Features.Pullout.Queries;
using GodrejWMS.Application.Features.StockMaster.Queries;
using GodrejWMS.Application.Features.Brands.Queries;
using GodrejWMS.Application.Features.Reports.Dtos;
using GodrejWMS.Application.Features.Reports.Queries;
using MediatR;

namespace GodrejWMS.Application.Features.Reports.Core;

public enum AnalyticsParamShape { None, DateRange, Search }

/// <summary>One of the specialized report queries that live outside the unified <see cref="ReportKind"/>
/// table (Inventory Aging, Valuation, FIFO-compliance checks, etc.) - the AI Assistant's second
/// routing target alongside <see cref="ReportKind"/>. <see cref="CreateRequest"/> builds the
/// concrete MediatR request from whatever the model filled in; <see cref="ExtractRows"/> pulls the
/// tabular rows out of that query's own DTO shape (a plain list, or the "Rows" property of a
/// summary DTO); <see cref="ExtraContext"/> optionally surfaces summary-level stats (averages,
/// counts) that aren't in the row list itself, for the AI's plain-English summary.</summary>
public sealed record AnalyticsToolDescriptor(
    string Name,
    string Description,
    AnalyticsParamShape ParamShape,
    Func<DateTimeOffset?, DateTimeOffset?, string?, IBaseRequest> CreateRequest,
    Func<object, IReadOnlyList<object>> ExtractRows,
    Func<object, string?>? ExtraContext = null,
    // The user needs ANY ONE of these permissions to be offered this target. Null/empty means the
    // default for report targets: Menu.ViewReports.
    IReadOnlyList<string>? AnyOfPermissions = null);

public static class AnalyticsToolCatalog
{
    public static readonly IReadOnlyList<AnalyticsToolDescriptor> Tools =
    [
        new("BrandMaster",
            "The configured Brand Master list. Use this for brand counts, active/inactive brand totals, or requests to list brand codes and descriptions.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetBrandsQuery(),
            raw => [.. ((IReadOnlyList<BrandDto>)raw)],
            raw =>
            {
                var brands = (IReadOnlyList<BrandDto>)raw;
                return $"TotalBrands={brands.Count}, ActiveBrands={brands.Count(x => x.IsActive)}, InactiveBrands={brands.Count(x => !x.IsActive)}";
            }),

        new("InventoryAging",
            "Current stock bucketed by age since manufacture (0-30 / 31-60 / 61-90 / 90+ days), crossed with fast/slow-mover velocity - finds slow-moving stock that has sat too long.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetInventoryAgingQuery(),
            raw => [.. ((IReadOnlyList<InventoryAgingRowDto>)raw)]),

        new("InventoryValuation",
            "Current stock valued at MRP price per SKU/material: total boxes and total value.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetInventoryValuationQuery(search),
            raw => [.. ((IReadOnlyList<InventoryValuationRowDto>)raw)]),

        new("WarehouseUtilizationByZone",
            "A simple zone-level percentage rollup of storage capacity utilization (locations, capacity, occupied, %) grouped by zone type (Fast/Reserve/Seasonal/DispatchNear). For a detailed rack/level breakdown instead, use the Capacity report kind.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetWarehouseUtilizationByZoneQuery(),
            raw => [.. ((WarehouseUtilizationDto)raw).ByZone]),

        new("MovementReasonsBreakdown",
            "Internal stock movements grouped by reason (Rack Reorganization, Space Optimization, Stock Consolidation, Operational Requirement, Supervisor Correction) with counts and quantities.",
            AnalyticsParamShape.DateRange,
            (from, to, _) => new GetMovementReasonsBreakdownQuery(from, to),
            raw => [.. ((IReadOnlyList<MovementReasonBreakdownRowDto>)raw)]),

        new("MovementActivityByUser",
            "Internal stock movements grouped by which user performed them: counts and quantities per user.",
            AnalyticsParamShape.DateRange,
            (from, to, _) => new GetMovementActivityByUserQuery(from, to),
            raw => [.. ((IReadOnlyList<MovementUserActivityRowDto>)raw)]),

        new("MovementLocationChurn",
            "Storage locations with the most internal-movement activity (moves in vs. out) - finds hot/high-churn locations.",
            AnalyticsParamShape.DateRange,
            (from, to, _) => new GetMovementLocationChurnQuery(from, to),
            raw => [.. ((IReadOnlyList<MovementLocationChurnRowDto>)raw)]),

        new("PulloutLocationUtilization",
            "Which zones/location types pullout picks came from most often: pick counts and quantities.",
            AnalyticsParamShape.DateRange,
            (from, to, _) => new GetPulloutLocationUtilizationQuery(from, to),
            raw => [.. ((IReadOnlyList<PulloutLocationUtilizationRowDto>)raw)]),

        new("PulloutStockAgeAtPick",
            "How old (days since manufacture) stock was when picked for a pullout - a FIFO-compliance check. Includes average/median age across picks.",
            AnalyticsParamShape.DateRange,
            (from, to, _) => new GetPulloutStockAgeAtPickQuery(from, to),
            raw => [.. ((PulloutStockAgeSummaryDto)raw).Rows],
            raw =>
            {
                var s = (PulloutStockAgeSummaryDto)raw;
                return $"PickCount={s.PickCount}, AverageAgeDays={s.AverageAgeDays:0.#}, MedianAgeDays={s.MedianAgeDays:0.#}";
            }),

        new("InwardPutawayTurnaround",
            "How long (hours) between a GRN/inward being received and its put-away being confirmed - a speed/SLA metric. Includes average/median hours across GRNs.",
            AnalyticsParamShape.DateRange,
            (from, to, _) => new GetInwardPutawayTurnaroundQuery(from, to),
            raw => [.. ((InwardTurnaroundSummaryDto)raw).Rows],
            raw =>
            {
                var s = (InwardTurnaroundSummaryDto)raw;
                return $"GrnCount={s.GrnCount}, ConfirmedCount={s.ConfirmedCount}, AverageHours={s.AverageHours:0.#}, MedianHours={s.MedianHours:0.#}";
            }),

        new("InwardRejectionReasons",
            "Rejected GRNs (inward transactions) grouped by rejection reason: counts and total requested boxes.",
            AnalyticsParamShape.DateRange,
            (from, to, _) => new GetInwardRejectionReasonsQuery(from, to),
            raw => [.. ((IReadOnlyList<InwardRejectionReasonRowDto>)raw)]),

        // ---- Role-scoped targets (not Reports-menu data): offered per permission, see AiTargetCatalog ----
        new("PendingInwardPutaways",
            "Inward (GRN without PKM) putaways that are still open: reference, date, status, lines and boxes. For a picker this is their own inward work; for a floor supervisor it is the putaway queue waiting for confirmation.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetInwardHistoryWithoutPkmQuery(Search: search, PageSize: 50),
            raw => [.. ((PaginatedList<InwardHistoryDto>)raw).Items],
            null,
            [PermissionKeys.Menu.ViewInwardNoPkm, PermissionKeys.Inward.Confirm]),

        new("PendingPulloutQueue",
            "Outward / pullout orders that are not yet confirmed or rejected and have picks: reference, date, status, lines and boxes - the queue a floor supervisor confirms.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetPulloutHistoryQuery(Search: search, IsConfirmed: false, IsRejected: false, OnlyWithPicks: true, PageSize: 50),
            raw => [.. ((PaginatedList<PulloutHistoryDto>)raw).Items],
            null,
            [PermissionKeys.Pullout.Confirm, PermissionKeys.Pullout.View]),

        new("StockAgeing",
            "Dashboard stock ageing: boxes by brand / AOP code / material in four age buckets (how long stock has been held).",
            AnalyticsParamShape.None,
            (_, _, _) => new GetDashboardStockAgingQuery(),
            raw => [.. ((IReadOnlyList<StockAgingRowDto>)raw)],
            null,
            [PermissionKeys.Menu.ViewDashboard]),

        // ---- single-record lookups: the reference / code / number goes in the search ----
        new("GrnLookup",
            "One inward (GRN) by its reference number, e.g. GRN-20261101-000001 (put the reference in the search): status, lines and boxes.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetInwardDetailByReferenceQuery(search ?? ""),
            raw => [.. ((InwardDetailDto)raw).Lines],
            raw =>
            {
                var d = (InwardDetailDto)raw;
                return $"Reference={d.ReferenceNumber}, Confirmed={d.IsConfirmed}, Rejected={d.IsRejected}, Lines={d.Lines.Count}, UnsavedUploadRows={d.UnsavedLines?.Count ?? 0}";
            },
            [PermissionKeys.Inward.View, PermissionKeys.Menu.ViewInward, PermissionKeys.Menu.ViewInwardNoPkm]),

        new("InwardUnsavedLines",
            "Rows of an inward upload that could not be put away (unknown or unreadable material, bad quantity) for one GRN, with the row ids needed to fix them. Put the GRN reference in the search.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetInwardUnsavedLinesQuery(search ?? ""),
            raw => [.. ((IReadOnlyList<InwardUnsavedLineRowDto>)raw)],
            null,
            [PermissionKeys.Inward.View, PermissionKeys.Inward.Create, PermissionKeys.Inward.Edit, PermissionKeys.Menu.ViewInward]),

        new("PulloutLookup",
            "One pullout (outward) by its reference number (put the reference in the search): status, lines and quantities.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetPulloutDetailByReferenceQuery(search ?? ""),
            raw => [.. ((PulloutDetailDto)raw).Lines],
            raw =>
            {
                var d = (PulloutDetailDto)raw;
                return $"Reference={d.ReferenceNumber}, StockPosted={d.IsConfirmed}, PickingConfirmed={d.PickingConfirmed}, Rejected={d.IsRejected}, Lines={d.Lines.Count}";
            },
            [PermissionKeys.Pullout.View, PermissionKeys.Menu.ViewPullout, PermissionKeys.Pullout.Pick]),

        new("MaterialSearch",
            "Search the material master by material number or words in the description (put it in the search): description, brand, sizes, pack size, status.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetMaterialsQuery(Search: search, PageSize: 50),
            raw => [.. ((PaginatedList<MaterialDto>)raw).Items],
            null,
            [PermissionKeys.Menu.ViewMaterials, PermissionKeys.Masters.View]),

        new("LocationLookup",
            "One storage location by its code, e.g. A-01-01 (put the code in the search): what it is and what is stored there.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetPalletPositionByCodeQuery(search ?? ""),
            raw =>
            {
                // One row per material stored there (with the location's own details), so "which material is in A-01-01?" can be answered.
                var p = (PalletPositionDto)raw;
                object Row(PalletPositionStockDto? s) => new
                {
                    Location = p.LocationCode, Zone = p.ZoneTypeName, Condition = p.LocationSubtypeName, p.Column, p.Level, p.IsActive,
                    MaterialNumber = s?.MaterialNumber, Material = s?.MaterialDescription, Pkm = s?.MfgMonthLabel, StockType = s?.StockSubtypeName, Boxes = s?.QuantityBoxes,
                    LocationCapacityBoxes = p.CapacityBoxes, LocationOccupiedBoxes = p.OccupiedBoxes, LocationFreeBoxes = p.FreeBoxes,
                };
                return p.Stock.Count == 0 ? [Row(null)] : [.. p.Stock.Select(s => Row(s))];
            },
            raw => { var p = (PalletPositionDto)raw; return $"Location={p.LocationCode}, Occupied={p.OccupiedBoxes:0.##}, Free={p.FreeBoxes?.ToString("0.##") ?? "n/a"}, Materials={p.Stock.Count}, Full={p.IsFull}"; },
            [PermissionKeys.Menu.ViewLocations, PermissionKeys.Menu.ViewRacks, PermissionKeys.Inventory.View]),

        new("DashboardSummary",
            "The dashboard headline numbers: total stock, capacity, occupancy and pending counts.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetStockSummaryQuery(),
            raw => [(StockSummaryDto)raw],
            null,
            [PermissionKeys.Menu.ViewDashboard]),

        new("AuditTrail",
            "Who did what and when across the portal (activity log): search by a word, material or reference, optionally within a date range.",
            AnalyticsParamShape.DateRange,
            (from, to, search) => new GetActivityLogsQuery(Search: search, From: from, To: to, PageSize: 50),
            raw => [.. ((PaginatedList<ActivityLogDto>)raw).Items.Select(x => (object)new { x.OccurredAt, x.UserName, x.Action, x.EntityName, x.EntityId, x.WarehouseName, x.Summary })],
            null,
            [PermissionKeys.Menu.ViewAuditTrail]),

        // ---- Cycle count ----
        new("CycleCountBatches",
            "Cycle count batches: schedule, status, how many locations / cards are counted, pending, submitted and awaiting review, completion %. Put a batch number or word in the search; optional date range.",
            AnalyticsParamShape.DateRange,
            (from, to, search) => new GetCycleCountBatchesQuery(Search: search, From: from, To: to, PageSize: 50),
            raw => [.. ((PaginatedList<CycleCountBatchDto>)raw).Items.Select(b => (object)new
            {
                b.BatchNumber, b.WarehouseName, b.Status, ScheduleFrom = b.ScheduleFrom, ScheduleTo = b.ScheduleTo, b.TotalLocations, b.TotalCards,
                b.CompletedCards, b.PendingCards, b.SubmittedCards, b.CompletionPercent, b.CreatedByUserName,
            })],
            null,
            [PermissionKeys.Menu.ViewCycleCount]),

        new("CycleCountDiscrepancies",
            "Cycle count locations where the counted stock differed from the system (discrepancies), per location and material. Put a batch number in the search; optional date range.",
            AnalyticsParamShape.DateRange,
            (from, to, search) => new GetCycleCountLocationReportQuery(new CycleCountReportFilter(From: from, To: to, BatchNumber: search), OnlyDiscrepancies: true),
            raw => [.. ((IReadOnlyList<CycleCountRowDto>)raw)],
            null,
            [PermissionKeys.CycleCount.Reports, PermissionKeys.Menu.ViewCycleCount]),

        new("MyScheduledReports",
            "The signed-in user's own scheduled reports: title, report, days, time, whether active, next and last run.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetMyScheduledReportsQuery(),
            raw => [.. ((IReadOnlyList<ScheduledReportDto>)raw)],
            null,
            [PermissionKeys.Ai.Chat]),

        // ---- the rest of the Reports menu and the list pages ----
        new("PendingConfirmationReport",
            "Everything waiting on a confirmation: GRNs whose put-aways are not all confirmed and posted pullouts whose pick-list is not confirmed, with how long each has waited and which are overdue (24 hours).",
            AnalyticsParamShape.None,
            (_, _, _) => new GetPendingConfirmationReportQuery(null, 24),
            raw => [.. ((PendingConfirmationReportDto)raw).Rows],
            raw => { var d = (PendingConfirmationReportDto)raw; return $"OverdueAfterHours={d.OverdueHours}, OverdueCount={d.OverdueCount}, WaitingInwardBoxes={d.WaitingInwardBoxes:0.##}, WaitingPulloutBoxes={d.WaitingPulloutBoxes:0.##}"; },
            [PermissionKeys.Menu.ViewReports]),

        new("StockReconciliation",
            "Stock reconciliation: where Current Inventory disagrees with the stock ledger or with what posted GRNs say should be on the shelf, with what to do about each.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetStockReconciliationReportQuery(null),
            raw => [.. ((StockReconciliationReportDto)raw).Issues],
            raw => { var d = (StockReconciliationReportDto)raw; return $"BatchesChecked={d.BatchesChecked}, GrnLinesChecked={d.GrnLinesChecked}, Issues={d.Issues.Count}, " + string.Join(", ", d.CountsByCheck.Select(x => $"{x.Key}={x.Value}")); },
            [PermissionKeys.Menu.ViewReports]),

        new("UnpostedOrders",
            "Orders that were uploaded but never posted to stock (still unposted).",
            AnalyticsParamShape.None,
            (_, _, _) => new GetUnpostedOrdersReportQuery(),
            raw => [.. ((IReadOnlyList<UnpostedOrderRowDto>)raw)],
            null,
            [PermissionKeys.Menu.ViewReports]),

        new("MaterialStockReport",
            "Stock per material with PKM, MRP, boxes and stock status (IN-STOCK / GIT). Put a material number or words in the search.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetMaterialStockReportQuery(new MaterialStockReportFilter(Search: search)),
            raw => [.. ((IReadOnlyList<MaterialStockReportRowDto>)raw)],
            null,
            [PermissionKeys.Menu.ViewReports]),

        new("LocationStockReport",
            "Stock per storage location (every active location, empty or not). Put a location code or words in the search.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetLocationStockReportQuery(new LocationStockReportFilter(Search: search)),
            raw => [.. ((IReadOnlyList<LocationStockReportRowDto>)raw)],
            null,
            [PermissionKeys.Menu.ViewReports]),

        new("ReservationLookup",
            "Why stock is reserved: inbound put-aways and outbound picks holding stock. Put a material number, location code, GRN or pick reference in the search.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetReservationLookupQuery(
                long.TryParse(search, out var material) ? material : null,
                search is not null && search.Contains('-') && !search.StartsWith("GRN", StringComparison.OrdinalIgnoreCase) && !search.StartsWith("PICK", StringComparison.OrdinalIgnoreCase) ? search : null,
                search is not null && search.StartsWith("GRN", StringComparison.OrdinalIgnoreCase) ? search : null,
                search is not null && search.StartsWith("PICK", StringComparison.OrdinalIgnoreCase) ? search : null),
            raw => { var d = (ReservationLookupResult)raw; return [.. d.Inbound.Cast<object>().Concat(d.Outbound)]; },
            raw => { var d = (ReservationLookupResult)raw; return $"Inbound={d.Inbound.Count}, Outbound={d.Outbound.Count}, Truncated={d.Truncated}"; },
            [PermissionKeys.Menu.ViewReports]),

        new("StockMovementHistory",
            "Internal stock movements (location to location): who moved what, from where to where, when and why. Put a material number or word in the search; optional date range.",
            AnalyticsParamShape.DateRange,
            (from, to, search) => new GetInventoryMovementHistoryQuery(Search: search, FromDate: ToDate(from), ToDate: ToDate(to?.AddDays(-1)), PageSize: 100),
            raw => [.. ((PaginatedList<InventoryMovementDto>)raw).Items],
            null,
            [PermissionKeys.Menu.ViewInventoryMovement]),

        new("InventoryAdjustments",
            "Stock adjustment requests with their ids, status (pending, approved, rejected), counted vs system quantity and reason - use the id to approve, reject or cancel. Put a word in the search.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetInventoryAdjustmentsQuery(Search: search, PageSize: 50),
            raw => [.. ((PaginatedList<InventoryAdjustmentListDto>)raw).Items],
            null,
            [PermissionKeys.Menu.ViewInventoryAdjustments]),

        new("MaterialConversions",
            "Material code conversion requests: old code to new code, warehouse, status.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetMaterialConversionsQuery(Search: search, PageSize: 50),
            raw => [.. ((PaginatedList<MaterialConversionDto>)raw).Items],
            null,
            [PermissionKeys.Menu.ViewMaterialConversion]),

        new("InventoryMaster",
            "The Current Inventory screen: stock by material, rack and location with boxes, PKM and status. Put a material number or words in the search.",
            AnalyticsParamShape.Search,
            (_, _, search) => new GetStockMasterQuery(MaterialSearch: search, PageSize: 100),
            raw => ItemsOf(raw),
            null,
            [PermissionKeys.Menu.ViewInventoryMaster]),

        new("RackList",
            "All racks: code, columns, levels, zone and location types, capacity.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetRacksQuery(),
            raw => [.. ((IReadOnlyList<RackDto>)raw)],
            null,
            [PermissionKeys.Menu.ViewRacks]),

        new("MyWarehouses",
            "The warehouses the signed-in user can access (code and name).",
            AnalyticsParamShape.None,
            (_, _, _) => new GetAccessibleWarehousesQuery(),
            raw => [.. ((IReadOnlyList<WarehouseOption>)raw)],
            null,
            [PermissionKeys.Menu.ViewReports, PermissionKeys.Inward.Create, PermissionKeys.Pullout.Create, PermissionKeys.Menu.ViewDashboard]),

        new("ConsolidatedPicklist",
            "The consolidated pick-list: boxes to pick grouped by AOP code / vehicle, with how much is done.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetConsolidatedPickListQuery(),
            raw => [.. ((ConsolidatedPickListDto)raw).Groups],
            raw => { var d = (ConsolidatedPickListDto)raw; return $"TotalBoxes={d.TotalBoxes:0.##}, DoneBoxes={d.DoneBoxes:0.##}, PercentDone={d.PercentDone}, Orders={d.OrderCount}"; },
            [PermissionKeys.Pullout.View, PermissionKeys.Menu.ViewPullout, PermissionKeys.Pullout.Pick]),

        new("LowStockLocations",
            "Pick locations running low: material, PKM, location, quantity against the threshold - candidates for a replenishment move.",
            AnalyticsParamShape.None,
            (_, _, _) => new GetLowStockLocationsQuery(),
            raw => [.. ((IReadOnlyList<LowStockLocationDto>)raw)],
            null,
            [PermissionKeys.Menu.ViewInventoryMaster, PermissionKeys.Inventory.Move]),

        // ---- Productivity analysis (a separately enabled feature; the same data as the Productivity analysis screen) ----
        new("PickerProductivity",
            "Productivity of each PICKER (people with the Pickers role only) on outward (pullout) orders: orders, items and boxes picked, active days, boxes per active day, average response time, short and skipped picks, share of the work. " +
            "Optional date range (default: last 30 days); put a picker's user name in the search to see one person.",
            AnalyticsParamShape.DateRange,
            (from, to, search) => new GetProductivityAnalysisQuery(ProductivityDirection.Outward, ToDate(from), ToDate(to?.AddDays(-1)), null, search, PickerRoleOnly: true),
            raw => [.. ((ProductivityAnalysisDto)raw).Pickers.Select(x => (object)new
            {
                x.UserName, x.FullName, x.Orders, x.Items, x.Boxes, x.Locations, x.ActiveDays, x.BoxesPerActiveDay,
                AverageResponse = Dur(x.AverageResponse), x.ShortPicks, x.SkippedPicks, SharePercent = x.SharePercent,
            })],
            raw => Kpis((ProductivityAnalysisDto)raw),
            [PermissionKeys.Reports.Productivity]),

        new("OutwardCompletionByUser",
            "Who completes OUTWARD (pullout / loading) orders and how fast: orders and boxes completed, average and median turnaround from upload to completion, share within target, rejections. Optional date range (default: last 30 days).",
            AnalyticsParamShape.DateRange,
            (from, to, search) => new GetProductivityAnalysisQuery(ProductivityDirection.Outward, ToDate(from), ToDate(to?.AddDays(-1)), null, search),
            raw => [.. ((ProductivityAnalysisDto)raw).Completers.Select(CompleterRow)],
            raw => Kpis((ProductivityAnalysisDto)raw),
            [PermissionKeys.Reports.Productivity]),

        new("InwardCompletionByUser",
            "Who completes INWARD (GRN put-away) orders and how fast: orders and boxes completed, average and median turnaround, share within target, rejections. Optional date range (default: last 30 days).",
            AnalyticsParamShape.DateRange,
            (from, to, search) => new GetProductivityAnalysisQuery(ProductivityDirection.Inward, ToDate(from), ToDate(to?.AddDays(-1)), null, search),
            raw => [.. ((ProductivityAnalysisDto)raw).Completers.Select(CompleterRow)],
            raw => Kpis((ProductivityAnalysisDto)raw),
            [PermissionKeys.Reports.Productivity])
    ];

    /// <summary>The items of a paged result whose item type is not named here (read by the "Items" property).</summary>
    private static IReadOnlyList<object> ItemsOf(object raw) =>
        raw.GetType().GetProperty("Items")?.GetValue(raw) is System.Collections.IEnumerable items ? [.. items.Cast<object>()] : [raw];

    private static DateOnly? ToDate(DateTimeOffset? d) => d is null ? null : DateOnly.FromDateTime(d.Value.UtcDateTime);

    /// <summary>"2h 15m" for a duration; the working-hours figure in brackets when it differs.</summary>
    private static string Dur(DurationDto? d)
    {
        static string F(double minutes) => minutes >= 60 ? $"{(int)(minutes / 60)}h {(int)Math.Round(minutes % 60)}m" : $"{Math.Round(minutes)}m";
        return d is null ? "" : $"{F(d.ElapsedMinutes)} (working {F(d.WorkingMinutes)})";
    }

    private static object CompleterRow(CompleterProductivityDto x) => new
    {
        x.UserName, x.FullName, x.Role, x.Orders, x.Boxes, AverageTurnaround = Dur(x.AverageTat), MedianTurnaround = Dur(x.MedianTat),
        WithinTargetPercent = x.WithinTargetPercent, AverageWait = Dur(x.AverageWait), x.Rejections,
    };

    private static string Kpis(ProductivityAnalysisDto d) =>
        $"Period={d.From:yyyy-MM-dd} to {d.To:yyyy-MM-dd}, Uploaded={d.Kpis.Uploaded}, Completed={d.Kpis.Completed}, Open={d.Kpis.Open}, Rejected={d.Kpis.Rejected}, " +
        $"AverageTurnaround={Dur(d.Kpis.Average)}, WithinTargetPercent={d.Kpis.WithinTargetPercent?.ToString() ?? "n/a"}";
}

/// <summary>Flattens either a <see cref="ReportRow"/> page (the unified Operational Reports shape)
/// or an <see cref="AnalyticsToolDescriptor"/> result (arbitrary DTO shape, via reflection) into
/// the same generic (columns, string-keyed rows) shape the AI Assistant page renders.</summary>
public static class AiResultFlattener
{
    private static string N(decimal v) => v.ToString("0.###");

    private static readonly (string Name, Func<ReportRow, string> Get)[] ReportColumns =
    [
        ("Warehouse", r => r.Warehouse), ("Reference", r => r.Reference), ("Type", r => r.Type),
        ("Date", r => r.Date?.ToLocalTime().ToString("dd MMM yyyy, hh:mm tt") ?? ""),
        ("Day", r => r.Date?.ToLocalTime().ToString("yyyy-MM-dd") ?? ""),
        ("SKU", r => r.Sku?.ToString() ?? ""), ("Description", r => r.Description), ("Design", r => r.Design),
        ("PKM", r => r.Pkm?.ToString() ?? ""), ("Zone", r => r.Zone), ("Rack", r => r.Rack), ("Location", r => r.Location),
        ("Source", r => r.Source), ("Destination", r => r.Destination),
        ("Quantity", r => N(r.Quantity)), ("Requested", r => N(r.Requested)), ("Completed", r => N(r.Completed)), ("Pending", r => N(r.Pending)),
        ("In", r => N(r.In)), ("Out", r => N(r.Out)), ("Capacity", r => N(r.Capacity)), ("Available", r => N(r.Available)),
        ("Locations", r => r.Locations.ToString()), ("Occupied Locations", r => r.OccupiedLocations.ToString()),
        ("Status", r => r.Status), ("User", r => r.User), ("Reason", r => r.Reason),
    ];

    /// <summary>All columns that actually carry data in these rows (empty and all-zero ones are left out). Wide on purpose: it lets a custom
    /// report group by user, day, zone and so on.</summary>
    public static (IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyDictionary<string, string>> Rows) FlattenReportRows(
        IReadOnlyList<ReportRow> items)
    {
        var used = ReportColumns.Where(c => c.Name == "Reference" || items.Any(r => c.Get(r) is { Length: > 0 } v && v != "0")).ToList();
        var columns = used.Select(c => c.Name).ToList();
        return (columns, [.. items.Select(r => (IReadOnlyDictionary<string, string>)used.ToDictionary(c => c.Name, c => c.Get(r)))]);
    }

    public static (IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyDictionary<string, string>> Rows) FlattenAnalyticsRows(
        IReadOnlyList<object> items)
    {
        if (items.Count == 0)
        {
            return ([], []);
        }

        var props = items[0].GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var columns = props.Select(Humanize).ToList();
        var rows = items
            .Select(item => (IReadOnlyDictionary<string, string>)props.ToDictionary(Humanize, p => FormatValue(p.GetValue(item))))
            .ToList();

        return (columns, rows);
    }

    private static string Humanize(PropertyInfo p) => Regex.Replace(p.Name, "(?<!^)([A-Z])", " $1");

    private static string FormatValue(object? value) => value switch
    {
        null => "",
        DateTimeOffset dto => dto.ToLocalTime().ToString("dd MMM yyyy, hh:mm tt"),
        double d => d.ToString("0.##"),
        decimal m => m.ToString("0.###"),
        string s => s,
        Enum e => e.ToString(),
        IFormattable f when value is not DateTimeOffset => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        // A nested list or object (for example the stock inside a location) as compact JSON, so nothing becomes "System.Collections...".
        _ => Compact(value),
    };

    private static string Compact(object value)
    {
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
            return json.Length > 600 ? json[..600] + "..." : json;
        }
        catch (Exception)
        {
            return value.ToString() ?? "";
        }
    }
}
