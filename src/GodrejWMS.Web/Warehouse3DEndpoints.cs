using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Racks.Queries;
using MediatR;
using Microsoft.AspNetCore.Components.Authorization;

namespace GodrejWMS.Web;

/// <summary>
/// Data for the Warehouse 3D page. The 3D viewer (wwwroot/viewer3d, the same files the mobile app shows) fetches it straight from the
/// browser with the sign-in cookie, so the ~1 MB warehouse model does not travel through the Blazor connection. Same paths and
/// permission as the PickersApi endpoints the app uses.
/// </summary>
public static class Warehouse3DEndpoints
{
    private const string Policy = "Permission:" + PermissionKeys.Menu.ViewWarehouse3D;

    public static void MapWarehouse3D(WebApplication app)
    {
        // The app's user and warehouse-access services read the Blazor authentication state; outside a Razor component it has to
        // be handed the signed-in user of this request first.
        var group = app.MapGroup("/api/warehouse-3d").AddEndpointFilter(async (context, next) =>
        {
            if (context.HttpContext.RequestServices.GetService<AuthenticationStateProvider>() is IHostEnvironmentAuthenticationStateProvider host)
            {
                host.SetAuthenticationState(Task.FromResult(new AuthenticationState(context.HttpContext.User)));
            }

            return await next(context);
        });

        group.MapGet("/warehouses", async (IWarehouseAccessService warehouses, CancellationToken cancellationToken) =>
                Results.Ok(await warehouses.GetAccessibleWarehousesAsync(cancellationToken)))
            .RequireAuthorization(Policy);

        group.MapGet("/{warehouseId:int}", async (int warehouseId, HttpContext http, IMediator mediator, CancellationToken cancellationToken) =>
            {
                try
                {
                    return Json(http, await mediator.Send(new GetWarehouse3DQuery(warehouseId), cancellationToken));
                }
                catch (UnauthorizedAccessException ex)
                {
                    return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
                }
            })
            .RequireAuthorization(Policy);
    }

    /// <summary>The model is about 1.9 MB of JSON; gzip brings it to roughly a tenth, which matters on the warehouse Wi-Fi and mobile data.</summary>
    private static IResult Json(HttpContext http, object value)
    {
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        if (!http.Request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Bytes(json, "application/json");
        }

        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(json);
        }

        http.Response.Headers.ContentEncoding = "gzip";
        http.Response.Headers.Vary = "Accept-Encoding";
        return Results.Bytes(buffer.ToArray(), "application/json");
    }
}
