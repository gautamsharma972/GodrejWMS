using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Inward.Queries;
using GodrejWMS.Application.Features.PendingOrders;
using GodrejWMS.Application.Features.Pullout.Commands;
using MediatR;

namespace GodrejWMS.PickersApi.Endpoints;

/// <summary>Pending Inward / Pending Pull-out (uploaded, not started), Initiate Unloading / Initiate Loading, and Refresh Put-away /
/// Refresh Pick - the same MediatR requests the web pages send, so the app and the web always behave the same.</summary>
public static class PendingOrderEndpoints
{
    public static RouteGroupBuilder MapPendingOrderEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/inward/pending", async (string? search, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                    Results.Ok(await mediator.Send(new GetPendingInwardQuery(search), cancellationToken))))
            .RequireAuthorization("Permission:" + PermissionKeys.Inward.ViewPending)
            .WithName("GetPendingInward");

        group.MapPost("/inward/{id:int}/initiate", async (int id, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                    Results.Ok(await mediator.Send(new InitiateInwardCommand(id), cancellationToken))))
            .RequireAuthorization("Permission:" + PermissionKeys.Inward.InitiateUnloading)
            .WithName("InitiateInward");

        group.MapGet("/pullout/pending", async (string? search, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                    Results.Ok(await mediator.Send(new GetPendingPulloutsQuery(search), cancellationToken))))
            .RequireAuthorization("Permission:" + PermissionKeys.Pullout.ViewPending)
            .WithName("GetPendingPullouts");

        group.MapPost("/pullout/{id:int}/initiate", async (int id, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                    Results.Ok(await mediator.Send(new InitiatePulloutCommand(id), cancellationToken))))
            .RequireAuthorization("Permission:" + PermissionKeys.Pullout.InitiateLoading)
            .WithName("InitiatePullout");

        // The two-way GRN <-> pick reference link: which pull-outs wait for a GRN, and which trucks a pull-out waits for.
        group.MapGet("/inward/{id:int}/links", async (int id, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                    Results.Ok(await mediator.Send(new GetInwardLinksQuery(id), cancellationToken))))
            .RequireAuthorization()
            .WithName("GetInwardLinks");

        group.MapGet("/pullout/{id:int}/links", async (int id, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                    Results.Ok(await mediator.Send(new GetPulloutLinksQuery(id), cancellationToken))))
            .RequireAuthorization()
            .WithName("GetPulloutLinks");

        // The Picker Workspace badges: pending orders and open work in one call.
        group.MapGet("/picker/pending-counts", async (IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                    Results.Ok(await mediator.Send(new GetPickerPendingCountsQuery(), cancellationToken))))
            .RequireAuthorization()
            .WithName("GetPickerPendingCounts");

        group.MapPost("/pullout/{referenceNumber}/refresh-pick", async (string referenceNumber, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                    Results.Ok(await mediator.Send(new RefreshPulloutPicksCommand(referenceNumber), cancellationToken))))
            .RequireAuthorization("Permission:" + PermissionKeys.Pullout.RefreshPick)
            .WithName("RefreshPulloutPick");

        // A GRN posted at Initiate re-allocates only the put-aways the picker has not acted on; an old reserve-then-confirm GRN is refreshed whole.
        group.MapPost("/inward/{id:int}/refresh-putaway", async (int id, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () =>
                {
                    var detail = await mediator.Send(new GetInwardDetailQuery(id), cancellationToken);
                    var result = detail.PostedAt.HasValue
                        ? await mediator.Send(new RefreshPostedInwardPutawayCommand(id), cancellationToken)
                        : await mediator.Send(new RefreshInwardPutawayCommand(id), cancellationToken);
                    return Results.Ok(result);
                }))
            .RequireAuthorization("Permission:" + PermissionKeys.Inward.RefreshPutaway)
            .WithName("RefreshInwardPutaway");

        return group;
    }
}
