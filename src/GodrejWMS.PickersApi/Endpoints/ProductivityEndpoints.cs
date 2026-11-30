using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Productivity;
using MediatR;

namespace GodrejWMS.PickersApi.Endpoints;

/// <summary>The Productivity Analysis for the app: the same read-only queries as the web screen (turnaround from order upload to
/// Unloading / Loading Completed, per user, with destination and AOP Code figures). Dates are left out for the last 30 days.</summary>
public static class ProductivityEndpoints
{
    public static RouteGroupBuilder MapProductivityEndpoints(this RouteGroupBuilder group)
    {
        const string policy = "Permission:" + PermissionKeys.Reports.Productivity;

        group.MapGet("/productivity/analysis", async (
                ProductivityDirection direction,
                DateOnly? from,
                DateOnly? to,
                int? warehouseId,
                string? user,
                IMediator mediator,
                CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () => Results.Ok(await mediator.Send(
                    new GetProductivityAnalysisQuery(direction, from, to, warehouseId, user), cancellationToken))))
            .RequireAuthorization(policy)
            .WithName("GetProductivityAnalysis");

        group.MapGet("/productivity/orders", async (
                ProductivityDirection direction,
                DateOnly? from,
                DateOnly? to,
                int? warehouseId,
                string? user,
                ProductivityOrderFilter? filter,
                int? pageNumber,
                IMediator mediator,
                CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () => Results.Ok(await mediator.Send(
                    new GetProductivityOrdersQuery(direction, from, to, warehouseId, user, filter ?? ProductivityOrderFilter.Late, pageNumber ?? 1, 20),
                    cancellationToken))))
            .RequireAuthorization(policy)
            .WithName("GetProductivityOrders");

        group.MapGet("/productivity/materials", async (
                DateOnly? from,
                DateOnly? to,
                int? warehouseId,
                IMediator mediator,
                CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () => Results.Ok(await mediator.Send(
                    new GetProductivityMaterialsQuery(from, to, warehouseId), cancellationToken))))
            .RequireAuthorization(policy)
            .WithName("GetProductivityMaterials");

        return group;
    }
}
