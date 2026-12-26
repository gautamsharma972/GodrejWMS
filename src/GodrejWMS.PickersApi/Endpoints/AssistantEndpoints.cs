using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Commands;
using GodrejWMS.Application.Features.Reports.Queries;
using GodrejWMS.Infrastructure.Services;
using MediatR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace GodrejWMS.PickersApi.Endpoints;

/// <summary>The AI assistant for every signed-in user. Which reports it can reach is decided inside the
/// handler from the caller's own permissions (a question outside their role comes back as a declined
/// answer), so this endpoint only needs a valid login - plus a daily cap per user so a hosted model's
/// cost stays predictable.</summary>
public static class AssistantEndpoints
{
    /// <summary>The AI Chat feature: on only while the Platform Admin has switched it on, and for roles the Superadmin granted it to.</summary>
    private const string Policy = "Permission:" + GodrejWMS.Application.Common.Permissions.PermissionKeys.Ai.Chat;

    public sealed record AskRequest(string Question);
    public sealed record ChatRequest(List<ChatMessage>? Messages);

    public static RouteGroupBuilder MapAssistantEndpoints(this RouteGroupBuilder group)
    {
        var g = group.MapGroup("/assistant");

        // Tells the app whether chat data leaves our servers, so it can ask the user for permission first. company = null: it does not.
        g.MapGet("/provider", (IOptions<AiOptions> ai) => Results.Ok(new { company = ai.Value.OutsideCompany }))
            .RequireAuthorization(Policy).WithName("AssistantProvider");

        g.MapPost("/ask", (AskRequest body, IMediator mediator, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                var question = body.Question?.Trim() ?? "";
                if (question.Length == 0) return Results.BadRequest(new { message = "Please type a question first." });
                if (question.Length > 500) return Results.BadRequest(new { message = "Please keep the question under 500 characters." });
                return Results.Ok(await mediator.Send(new AskAiReportQuery(question), ct));
            }))
            .RequireAuthorization(Policy).WithName("AskAssistant");

        // Multi-turn chat with tools (tables, charts, exports, drafts). Never saves data on its own; costs more per message than /ask, so it has its own cap.
        g.MapPost("/chat", (ChatRequest body, IMediator mediator, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                if (body.Messages is not { Count: > 0 }) return Results.BadRequest(new { message = "Please type a question first." });
                return Results.Ok(await mediator.Send(new AskAiChatQuery(body.Messages), ct));
            }))
            .RequireAuthorization(Policy).WithName("AssistantChat");

        // The user's own tap on Confirm for a change Nexa prepared; the command checks the import permission again.
        g.MapPost("/actions/{id}/confirm", (string id, IMediator mediator, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () => Results.Ok(await mediator.Send(new ConfirmAiActionCommand(id), ct))))
            .RequireAuthorization(Policy).WithName("AssistantConfirm");

        g.MapPost("/actions/{id}/cancel", (string id, IMediator mediator, CancellationToken ct) =>
            ApiExceptionMapping.RunAsync(async () =>
            {
                await mediator.Send(new CancelAiActionCommand(id), ct);
                return Results.NoContent();
            }))
            .RequireAuthorization(Policy).WithName("AssistantCancel");

        // Files the chat generated; only the user who asked can fetch them.
        g.MapGet("/download/{id}", (string id, IAiDownloadStore store, ICurrentUserService user) =>
            {
                var file = string.IsNullOrEmpty(user.UserId) ? null : store.Get(user.UserId, id);
                return file is null
                    ? Results.NotFound(new { message = "That file has expired. Ask for it again." })
                    : Results.File(file.Bytes, file.ContentType, file.FileName);
            })
            .RequireAuthorization(Policy).WithName("AssistantDownload");

        return group;
    }
}
