using System.Collections.Concurrent;
using System.Reflection;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;

namespace GodrejWMS.Application.Common.Behaviours;

/// <summary>Runs before validation and the handler: rejects a request whose [RequiresPermission] / [RequiresRole] the current user
/// does not satisfy, so authorization no longer depends on a page hiding a button.</summary>
public sealed class AuthorizationBehaviour<TRequest, TResponse>(
    IPermissionService permissions, ICurrentUserService currentUser, IApplicationDbContextFactory dbFactory)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, (RequiresPermissionAttribute[] Permissions, RequiresRoleAttribute[] Roles)> Cache = new();

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var (permissionRules, roleRules) = Cache.GetOrAdd(typeof(TRequest), type =>
            (type.GetCustomAttributes<RequiresPermissionAttribute>(true).ToArray(), type.GetCustomAttributes<RequiresRoleAttribute>(true).ToArray()));

        if (permissionRules.Length == 0 && roleRules.Length == 0)
        {
            return await next(cancellationToken);
        }

        if (string.IsNullOrEmpty(currentUser.UserId))
        {
            throw new ForbiddenAccessException("You must be signed in to do this.");
        }

        foreach (var rule in roleRules)
        {
            if (!rule.AnyOf.Any(currentUser.IsInRole))
            {
                throw new ForbiddenAccessException("You do not have the role required for this action.");
            }
        }

        // Platform Admin skips the permission rules below, but a feature the organization has switched
        // off is unavailable to everyone, so refuse it here before that bypass applies.
        var gatedKeys = permissionRules.SelectMany(r => r.AnyOf).Where(OrganizationFeatureGate.IsGated).Distinct().ToArray();
        if (gatedKeys.Length > 0 && currentUser.IsInRole(KnownRoles.PlatformAdmin))
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            foreach (var key in gatedKeys)
            {
                if (!await db.OrganizationSettings.IsEnabledAsync(key, cancellationToken))
                {
                    throw new ForbiddenAccessException("This feature is not enabled for your organization.");
                }
            }
        }

        if (permissionRules.Length > 0 && !currentUser.IsInRole(KnownRoles.PlatformAdmin))
        {
            foreach (var rule in permissionRules)
            {
                var allowed = false;
                foreach (var key in rule.AnyOf)
                {
                    if (await permissions.HasPermissionAsync(key, cancellationToken))
                    {
                        allowed = true;
                        break;
                    }
                }

                if (!allowed)
                {
                    throw new ForbiddenAccessException("You do not have permission to do this.");
                }
            }
        }

        return await next(cancellationToken);
    }
}
