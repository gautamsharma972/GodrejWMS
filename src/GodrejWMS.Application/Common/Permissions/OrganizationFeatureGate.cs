using GodrejWMS.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Common.Permissions;

/// <summary>Per-organization on/off switches (set by a Platform Admin in OrganizationSettings) for features
/// that are controlled by a permission key. While a feature is off its key counts as not granted for
/// everyone, Superadmin included, but the stored role grants are left alone so switching it back on
/// restores them. Every place that reads granted keys applies <see cref="WhereFeatureEnabled"/>.</summary>
public static class OrganizationFeatureGate
{
    /// <summary>The permission keys that exist only while the organization has switched their feature on.</summary>
    public static readonly IReadOnlyList<string> GatedKeys =
        [PermissionKeys.Reports.Productivity, PermissionKeys.Ai.Chat, PermissionKeys.Ai.Imports];

    public static bool IsGated(string permissionKey) => GatedKeys.Contains(permissionKey);

    /// <summary>Removes grants of switched-off features from a RolePermissions query. AI Imports also needs AI Chat on,
    /// because imports are run from the chat.</summary>
    public static IQueryable<Domain.Entities.RolePermission> WhereFeatureEnabled(
        this IQueryable<Domain.Entities.RolePermission> grants, IQueryable<Domain.Entities.OrganizationSettings> settings)
        => grants.Where(p =>
            (p.PermissionKey != PermissionKeys.Reports.Productivity || settings.Any(s => s.ProductivityAnalysisEnabled))
            && (p.PermissionKey != PermissionKeys.Ai.Chat || settings.Any(s => s.AiChatEnabled))
            && (p.PermissionKey != PermissionKeys.Ai.Imports || settings.Any(s => s.AiChatEnabled && s.AiImportsEnabled)));

    /// <summary>True when the key is not gated, or its feature is switched on.</summary>
    public static async Task<bool> IsEnabledAsync(
        this IQueryable<Domain.Entities.OrganizationSettings> settings, string permissionKey, CancellationToken cancellationToken = default)
        => permissionKey switch
        {
            PermissionKeys.Reports.Productivity => await settings.AnyAsync(s => s.ProductivityAnalysisEnabled, cancellationToken),
            PermissionKeys.Ai.Chat => await settings.AnyAsync(s => s.AiChatEnabled, cancellationToken),
            PermissionKeys.Ai.Imports => await settings.AnyAsync(s => s.AiChatEnabled && s.AiImportsEnabled, cancellationToken),
            _ => true,
        };
}
