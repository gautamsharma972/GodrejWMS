using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Chat;
using MediatR;

namespace GodrejWMS.Application.Features.Reports.Commands;

/// <summary>The user's own tap on Confirm: runs the import they previewed. The AI cannot send this - only the portal UI does,
/// from a button. The import command underneath checks the user's permissions again and writes the normal audit trail.</summary>
[RequiresPermission(PermissionKeys.Ai.Imports)]
public sealed record ConfirmAiActionCommand(string ActionId) : IRequest<AiImportPreview>;

public sealed class ConfirmAiActionHandler(IAiActionStore actions, IAiUploadStore uploads, IAiImportService imports, ICurrentUserService user, IAiActionLogger actionLog)
    : IRequestHandler<ConfirmAiActionCommand, AiImportPreview>
{
    public async Task<AiImportPreview> Handle(ConfirmAiActionCommand request, CancellationToken cancellationToken)
    {
        var userId = user.UserId ?? throw new ForbiddenAccessException("You must be signed in.");
        var action = actions.Take(userId, request.ActionId);
        if (action is null)
        {
            await actionLog.LogAsync(new AiActionRecord("confirm", "unknown", "Confirm pressed for an expired or already-used confirmation.", "refused"), cancellationToken);
            throw new AiAssistantUnavailableException("This confirmation has expired or was already used. Please upload the file again.");
        }

        var file = uploads.Get(userId, action.UploadId);
        if (file is null)
        {
            await actionLog.LogAsync(new AiActionRecord("confirm", action.Title, "The uploaded file had expired.", "refused"), cancellationToken);
            throw new AiAssistantUnavailableException("The uploaded file has expired. Please upload it again.");
        }

        try
        {
            var result = await imports.CommitAsync(action.Kind, file.Bytes, action.WarehouseId, cancellationToken);
            await actionLog.LogAsync(new AiActionRecord("confirm", $"{action.Kind}: {action.Title}", string.Join(" | ", result.Lines), "ok"), cancellationToken);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await actionLog.LogAsync(new AiActionRecord("confirm", $"{action.Kind}: {action.Title}", "Nothing was saved.", "failed", ex.Message), cancellationToken);
            throw;
        }
    }
}

/// <summary>The user chose Cancel: the pending import is forgotten.</summary>
[RequiresPermission(PermissionKeys.Ai.Imports)]
public sealed record CancelAiActionCommand(string ActionId) : IRequest;

public sealed class CancelAiActionHandler(IAiActionStore actions, ICurrentUserService user, IAiActionLogger actionLog) : IRequestHandler<CancelAiActionCommand>
{
    public async Task Handle(CancelAiActionCommand request, CancellationToken cancellationToken)
    {
        if (user.UserId is { } id)
        {
            var pending = actions.Take(id, request.ActionId);
            if (pending is not null) await actionLog.LogAsync(new AiActionRecord("cancel", $"{pending.Kind}: {pending.Title}", "The user cancelled the preview.", "ok"), cancellationToken);
        }
    }
}
