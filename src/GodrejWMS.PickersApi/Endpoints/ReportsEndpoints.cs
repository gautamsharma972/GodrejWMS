using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Core;
using GodrejWMS.Application.Features.Reports.Queries;
using MediatR;

namespace GodrejWMS.PickersApi.Endpoints;

/// <summary>The web Reports pages' data for the admin / head-supervisor app. Read-only, with an Excel export on every list.
/// Most report handlers carry no permission check of their own (the web pages gate them), so the group policy
/// (Menu.ViewReports) is the gate. Passing <c>export=true</c> returns the same data as an .xlsx instead of JSON and additionally
/// needs Reports.Export.</summary>
public static class ReportsEndpoints
{
    private const string Policy = "Permission:" + PermissionKeys.Menu.ViewReports;
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static RouteGroupBuilder MapReportsEndpoints(this RouteGroupBuilder group)
    {
        var g = group.MapGroup("/reports").RequireAuthorization(Policy);

        g.MapGet("/warehouses", (IMediator m, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () => Results.Ok(await m.Send(new GetAccessibleWarehousesQuery(), ct))))
            .WithName("GetReportWarehouses");

        g.MapGet("/operations", (ReportKind kind, int? warehouseId, string? search, string? location, string? zone, string? rack,
                int? column, int? level, long? sku, string? design, int? pkm, DateTimeOffset? fromDate, DateTimeOffset? toDate,
                string? status, string? user, string? reference, int? page, int? pageSize, string? sort, bool? descending, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var filter = new ReportFilter(warehouseId, search, location, zone, rack, column, level, sku, design, pkm,
                    fromDate, toDate, status, user, reference);
                var sortBy = string.IsNullOrWhiteSpace(sort) ? "reference" : sort;
                if (export == true)
                {
                    var all = await m.Send(new GetOperationalReportQuery(kind, filter, 1, 10000, sortBy, descending ?? false), ct);
                    return await Reply(true, kind.ToString(), all, all.Items, p, x, ct);
                }

                var data = await m.Send(new GetOperationalReportQuery(kind, filter,
                    page is > 0 ? page.Value : 1, pageSize is > 0 ? pageSize.Value : 50, sortBy, descending ?? false), ct);
                return Results.Ok(data);
            })).WithName("GetOperationsReport");

        // --- Inward ---
        g.MapGet("/inward/rejection-reasons", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetInwardRejectionReasonsQuery(fromDate, toDate), ct);
                return await Reply(export, "Inward rejection reasons", rows, rows, p, x, ct);
            })).WithName("GetInwardRejectionReasons");

        g.MapGet("/inward/turnaround", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var data = await m.Send(new GetInwardPutawayTurnaroundQuery(fromDate, toDate), ct);
                return await Reply(export, "Inward put-away turnaround", data, data.Rows, p, x, ct);
            })).WithName("GetInwardTurnaround");

        g.MapGet("/inward/exceptions", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetInwardExceptionsQuery(fromDate, toDate), ct);
                return await Reply(export, "Inward exceptions", rows, rows, p, x, ct);
            })).WithName("GetInwardExceptions");

        // --- Pullout ---
        g.MapGet("/pullout/stock-age", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var data = await m.Send(new GetPulloutStockAgeAtPickQuery(fromDate, toDate), ct);
                return await Reply(export, "Pullout stock age at pick", data, data.Rows, p, x, ct);
            })).WithName("GetPulloutStockAge");

        g.MapGet("/pullout/location-utilization", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetPulloutLocationUtilizationQuery(fromDate, toDate), ct);
                return await Reply(export, "Pullout location utilization", rows, rows, p, x, ct);
            })).WithName("GetPulloutLocationUtilization");

        g.MapGet("/pullout/exceptions", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetPulloutExceptionsQuery(fromDate, toDate), ct);
                return await Reply(export, "Pullout exceptions", rows, rows, p, x, ct);
            })).WithName("GetPulloutExceptions");

        // --- Movement ---
        g.MapGet("/movement/reasons", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetMovementReasonsBreakdownQuery(fromDate, toDate), ct);
                return await Reply(export, "Movement reasons", rows, rows, p, x, ct);
            })).WithName("GetMovementReasons");

        g.MapGet("/movement/by-user", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetMovementActivityByUserQuery(fromDate, toDate), ct);
                return await Reply(export, "Movement activity by user", rows, rows, p, x, ct);
            })).WithName("GetMovementByUser");

        g.MapGet("/movement/location-churn", (DateTimeOffset? fromDate, DateTimeOffset? toDate, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetMovementLocationChurnQuery(fromDate, toDate), ct);
                return await Reply(export, "Movement location churn", rows, rows, p, x, ct);
            })).WithName("GetMovementLocationChurn");

        // --- Inventory ---
        g.MapGet("/inventory/aging", (bool? export, IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetInventoryAgingQuery(), ct);
                return await Reply(export, "Inventory aging", rows, rows, p, x, ct);
            })).WithName("GetInventoryAging");

        g.MapGet("/inventory/utilization", (bool? export, IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var data = await m.Send(new GetWarehouseUtilizationByZoneQuery(), ct);
                return await Reply(export, "Utilization by zone", data, data.ByZone, p, x, ct);
            })).WithName("GetInventoryUtilization");

        g.MapGet("/inventory/valuation", (string? search, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetInventoryValuationQuery(search), ct);
                return await Reply(export, "Inventory valuation", rows, rows, p, x, ct);
            })).WithName("GetInventoryValuation");

        // --- Pending / exceptions ---
        g.MapGet("/pending-confirmation", (int? warehouseId, int? overdueHours, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var data = await m.Send(new GetPendingConfirmationReportQuery(warehouseId, overdueHours is > 0 ? overdueHours.Value : 24), ct);
                return await Reply(export, "Pending confirmation", data, data.Rows, p, x, ct);
            })).WithName("GetPendingConfirmationReport");

        g.MapGet("/reconciliation", (int? warehouseId, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var data = await m.Send(new GetStockReconciliationReportQuery(warehouseId), ct);
                return await Reply(export, "Stock reconciliation", data, data.Issues, p, x, ct);
            })).WithName("GetStockReconciliationReport");

        g.MapGet("/unposted-orders", (bool? export, IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetUnpostedOrdersReportQuery(), ct);
                return await Reply(export, "Unposted orders", rows, rows, p, x, ct);
            })).WithName("GetUnpostedOrdersReport");

        // --- Stock lookups ---
        g.MapGet("/material-stock", (int? warehouseId, string? search, int? pkmFrom, int? pkmTo, decimal? minMrp, decimal? maxMrp,
                decimal? minBoxes, decimal? maxBoxes, string? status, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetMaterialStockReportQuery(new MaterialStockReportFilter(
                    warehouseId, search, pkmFrom, pkmTo, minMrp, maxMrp, minBoxes, maxBoxes, status)), ct);
                return await Reply(export, "Material stock", rows, rows, p, x, ct);
            })).WithName("GetMaterialStockReport");

        g.MapGet("/location-stock", (int? warehouseId, string? search, string? status, bool? export,
                IMediator m, IExcelService x, IPermissionService p, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var rows = await m.Send(new GetLocationStockReportQuery(new LocationStockReportFilter(warehouseId, search, status)), ct);
                if (export == true)
                {
                    if (!await p.HasPermissionAsync(PermissionKeys.Reports.Export, ct))
                    {
                        return Forbidden();
                    }

                    return Results.File(x.WriteLocationStockReport(rows), XlsxContentType, FileName("Location stock"));
                }

                return Results.Ok(rows);
            })).WithName("GetLocationStockReport");

        g.MapGet("/reservations", (long? materialCode, string? locationCode, string? grnReference, string? pickReference,
                bool? includeConfirmed, IMediator m, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () => Results.Ok(await m.Send(
                new GetReservationLookupQuery(materialCode, locationCode, grnReference, pickReference, includeConfirmed ?? false), ct))))
            .WithName("GetReservationLookup");

        g.MapGet("/reservations/options", (IMediator m, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () => Results.Ok(await m.Send(new GetReservationReferenceOptionsQuery(), ct))))
            .WithName("GetReservationReferenceOptions");

        return group;
    }

    /// <summary>JSON by default; with <c>export=true</c> the user must also hold Reports.Export and gets the rows as an .xlsx.</summary>
    private static async Task<IResult> Reply<TData, TRow>(
        bool? export, string title, TData data, IEnumerable<TRow> exportRows,
        IPermissionService permissions, IExcelService excel, CancellationToken ct)
    {
        if (export != true)
        {
            return Results.Ok(data);
        }

        if (!await permissions.HasPermissionAsync(PermissionKeys.Reports.Export, ct))
        {
            return Forbidden();
        }

        var (headers, rows) = ReportTableBuilder.Build(exportRows);
        return Results.File(excel.WriteTable(title, headers, rows), XlsxContentType, FileName(title));
    }

    private static IResult Forbidden() =>
        Results.Json(new { message = "You do not have permission to export reports." }, statusCode: StatusCodes.Status403Forbidden);

    private static string FileName(string title) =>
        $"{title.Replace(' ', '-')}-{DateTime.UtcNow:yyyyMMdd-HHmm}.xlsx";
}
