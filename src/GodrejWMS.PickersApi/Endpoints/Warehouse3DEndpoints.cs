using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Racks.Queries;
using MediatR;

namespace GodrejWMS.PickersApi.Endpoints;

/// <summary>The Warehouse 3D view in the mobile app. The app shows the same viewer as the web page (served from /viewer3d), and the
/// viewer reads these two endpoints - the web app has the same two paths, signed in by cookie instead of token.</summary>
public static class Warehouse3DEndpoints
{
    private const string Policy = "Permission:" + PermissionKeys.Menu.ViewWarehouse3D;

    public static RouteGroupBuilder MapWarehouse3DEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/warehouse-3d/warehouses", async (IWarehouseAccessService warehouses, CancellationToken cancellationToken) =>
                Results.Ok(await warehouses.GetAccessibleWarehousesAsync(cancellationToken)))
            .RequireAuthorization(Policy)
            .WithName("GetWarehouse3DWarehouses");

        group.MapGet("/warehouse-3d/{warehouseId:int}", async (int warehouseId, HttpContext http, IMediator mediator, CancellationToken cancellationToken) =>
                await ApiExceptionMapping.RunAsync(async () => Json(http, await mediator.Send(new GetWarehouse3DQuery(warehouseId), cancellationToken))))
            .RequireAuthorization(Policy)
            .WithName("GetWarehouse3D");

        return group;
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
