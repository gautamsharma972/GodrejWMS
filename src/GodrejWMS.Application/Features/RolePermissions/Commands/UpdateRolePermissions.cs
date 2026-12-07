using FluentValidation;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.RolePermissions.Commands;

public sealed record RolePermissionAssignment(string RoleName, string PermissionKey, bool IsGranted);

/// <summary>Bulk-updates the permission matrix. Superadmin-only - and Superadmin's own row is
/// never actually applied even if submitted differently, since Superadmin always has every
/// permission by definition (organization-wide access per spec section 5.1), so there is nothing
/// to "lock yourself out of" here the way there would be for the other four roles.</summary>
[RequiresPermission(PermissionKeys.Users.ConfigurePermissions)]
public sealed record UpdateRolePermissionsCommand(IReadOnlyList<RolePermissionAssignment> Assignments) : IRequest;

public sealed class UpdateRolePermissionsValidator : AbstractValidator<UpdateRolePermissionsCommand>
{
    public UpdateRolePermissionsValidator(ICurrentUserService currentUser)
    {
        RuleFor(x => x)
            .Must(_ => currentUser.IsPlatformLevel())
            .WithMessage("Only Superadmin can configure role permissions.");
        RuleForEach(x => x.Assignments).ChildRules(a =>
        {
            a.RuleFor(m => m.RoleName).NotEmpty();
            a.RuleFor(m => m.PermissionKey).Must(k => PermissionKeys.All.Contains(k))
                .WithMessage("Unknown permission key.");
        });
    }
}

public sealed class UpdateRolePermissionsHandler(IApplicationDbContext db, PermissionRevision permissionRevision)
    : IRequestHandler<UpdateRolePermissionsCommand>
{
    public async Task Handle(UpdateRolePermissionsCommand request, CancellationToken cancellationToken)
    {
        var byKey = await db.RolePermissions
            .ToDictionaryAsync(p => (p.RoleName, p.PermissionKey), cancellationToken);

        var featureOn = new Dictionary<string, bool>();
        foreach (var key in OrganizationFeatureGate.GatedKeys)
        {
            featureOn[key] = await db.OrganizationSettings.AsNoTracking().IsEnabledAsync(key, cancellationToken);
        }

        foreach (var assignment in request.Assignments)
        {
            // A switched-off feature cannot be granted; its stored grants stay as they are.
            if (OrganizationFeatureGate.IsGated(assignment.PermissionKey) && !featureOn[assignment.PermissionKey])
            {
                continue;
            }

            // Superadmin and Platform Admin are always fully granted - see class remarks.
            if (assignment.RoleName is "Superadmin" or KnownRoles.PlatformAdmin)
            {
                continue;
            }

            if (byKey.TryGetValue((assignment.RoleName, assignment.PermissionKey), out var row))
            {
                row.IsGranted = assignment.IsGranted;
            }
            else
            {
                // A permission added after this role was created has no row yet (e.g. Cycle Count
                // keys on older roles); create it so the toggle is saved instead of silently dropped.
                var created = new Domain.Entities.RolePermission
                {
                    RoleName = assignment.RoleName,
                    PermissionKey = assignment.PermissionKey,
                    IsGranted = assignment.IsGranted,
                };
                db.RolePermissions.Add(created);
                byKey[(created.RoleName, created.PermissionKey)] = created;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        permissionRevision.Increment();
    }
}
