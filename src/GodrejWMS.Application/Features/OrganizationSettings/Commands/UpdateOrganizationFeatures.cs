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
public sealed record UpdateOrganizationFeaturesCommand(bool ProductivityAnalysisEnabled) : IRequest;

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
        await db.SaveChangesAsync(cancellationToken);

        // Open sessions re-read their granted keys on the next permission check.
        permissionRevision.Increment();
    }
}
