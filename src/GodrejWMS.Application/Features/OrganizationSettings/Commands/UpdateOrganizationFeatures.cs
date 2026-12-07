using FluentValidation;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.OrganizationSettings.Commands;

/// <summary>Switches optional features on or off for the organization. Platform Admin only. While a feature is
/// off nobody can use it; the role grants stay stored, so switching it back on restores them.</summary>
[RequiresRole(KnownRoles.PlatformAdmin)]
public sealed record UpdateOrganizationFeaturesCommand(bool ProductivityAnalysisEnabled, bool AiChatEnabled = false, bool AiImportsEnabled = false,
    IReadOnlyList<string>? AiDisabledOperations = null, IReadOnlyDictionary<string, int>? AiRoleHourlyLimits = null) : IRequest;

public sealed class UpdateOrganizationFeaturesValidator : AbstractValidator<UpdateOrganizationFeaturesCommand>
{
    public UpdateOrganizationFeaturesValidator(ICurrentUserService currentUser)
    {
        RuleFor(x => x)
            .Must(_ => currentUser.IsInRole(KnownRoles.PlatformAdmin))
            .WithMessage("Only Platform Admin can configure organization features.");
    }
}

public sealed class UpdateOrganizationFeaturesHandler(IApplicationDbContext db, PermissionRevision permissionRevision)
    : IRequestHandler<UpdateOrganizationFeaturesCommand>
{
    public async Task Handle(UpdateOrganizationFeaturesCommand request, CancellationToken cancellationToken)
    {
        var settings = await db.OrganizationSettings.SingleAsync(cancellationToken);
        settings.ProductivityAnalysisEnabled = request.ProductivityAnalysisEnabled;
        settings.AiChatEnabled = request.AiChatEnabled;
        // Imports run from the chat, so they cannot stay on without it.
        settings.AiImportsEnabled = request.AiChatEnabled && request.AiImportsEnabled;
        settings.AiDisabledOperations = string.Join(',', Features.Reports.Chat.AiOperations.Parse(string.Join(',', request.AiDisabledOperations ?? [])));
        // null = leave the caps as they are (older callers); an empty map clears them all.
        if (request.AiRoleHourlyLimits is not null) settings.AiRoleHourlyLimits = Features.Reports.Chat.AiRoleLimits.Serialize(request.AiRoleHourlyLimits);
        await db.SaveChangesAsync(cancellationToken);

        // Open sessions re-read their granted keys on the next permission check.
        permissionRevision.Increment();
    }
}
