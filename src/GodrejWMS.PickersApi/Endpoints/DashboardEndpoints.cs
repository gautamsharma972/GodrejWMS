using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Seasons.Queries;
using GodrejWMS.Application.Features.StockMaster.Queries;
using MediatR;

namespace GodrejWMS.PickersApi.Endpoints;

/// <summary>The Warehouse Dashboard's data sources (stock summary, seasons and stock ageing) for the admin / head-supervisor app. Read-only.
/// The handlers have no permission check of their own - the web page gates them - so the policy here is the gate.</summary>
public static class DashboardEndpoints
{
    private const string Policy = "Permission:" + PermissionKeys.Menu.ViewDashboard;

    public static RouteGroupBuilder MapDashboardEndpoints(this RouteGroupBuilder group)
    {
        var g = group.MapGroup("/dashboard");

        g.MapGet("/summary", (IMediator mediator, CancellationToken ct) =>
                ApiExceptionMapping.RunAsync(async () => Results.Ok(await mediator.Send(new GetStockSummaryQuery(), ct))))
            .RequireAuthorization(Policy).WithName("GetDashboardSummary");

        g.MapGet("/seasons", (IMediator mediator, CancellationToken ct) =>
                ApiExceptionMapping.RunAsync(async () => Results.Ok(await mediator.Send(new GetSeasonsQuery(), ct))))
            .RequireAuthorization(Policy).WithName("GetDashboardSeasons");

        // Stock on hand by material and age group; the app filters and adds the rows up itself, exactly like the web dashboard.
        g.MapGet("/stock-aging", (IMediator mediator, CancellationToken ct) =>
                ApiExceptionMapping.RunAsync(async () => Results.Ok(await mediator.Send(new GetDashboardStockAgingQuery(), ct))))
            .RequireAuthorization(Policy).WithName("GetDashboardStockAging");

        return group;
    }
}
