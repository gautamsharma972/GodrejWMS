using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Behaviours;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.OrganizationSettings.Commands;
using GodrejWMS.Application.Features.RolePermissions.Commands;
using GodrejWMS.Application.Features.RolePermissions.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Runtime.CompilerServices;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>The Platform Admin's per-organization switch for Productivity analysis: while off, the key counts as
/// not granted for everyone and is hidden from the matrix, whatever RolePermissions says.</summary>
public class OrganizationFeatureGateTests
{
    private const string Key = PermissionKeys.Reports.Productivity;

    [Fact]
    public async Task WhereFeatureEnabled_DropsTheKeyWhileOff_AndKeepsOtherKeys()
    {
        await using var db = await SeedAsync(enabled: false);

        var keys = await db.RolePermissions.WhereFeatureEnabled(db.OrganizationSettings).Select(p => p.PermissionKey).ToListAsync();

        Assert.DoesNotContain(Key, keys);
        Assert.Contains(PermissionKeys.Reports.View, keys);
    }

    [Fact]
    public async Task WhereFeatureEnabled_KeepsTheKeyOnceSwitchedOn()
    {
        await using var db = await SeedAsync(enabled: true);

        Assert.Contains(Key, await db.RolePermissions.WhereFeatureEnabled(db.OrganizationSettings).Select(p => p.PermissionKey).ToListAsync());
    }

    [Fact]
    public async Task PermissionService_DeniesSuperadminWhileOff_AndGrantsAgainWhenSwitchedOn()
    {
        await using var db = await SeedAsync(enabled: false);
        var revision = new PermissionRevision();
        var service = new PermissionService(new SharedDb(db), new TestUser("u1", "Superadmin"), revision);

        Assert.False(await service.HasPermissionAsync(Key));
        Assert.True(await service.HasPermissionAsync(PermissionKeys.Reports.View));

        await new UpdateOrganizationFeaturesHandler(db, revision).Handle(new UpdateOrganizationFeaturesCommand(true), default);

        Assert.True(await service.HasPermissionAsync(Key));     // revision bump makes the cached grants reload
        Assert.True((await db.OrganizationSettings.SingleAsync()).ProductivityAnalysisEnabled);
    }

    [Fact]
    public async Task SwitchingOff_KeepsTheStoredGrants_SoSwitchingOnRestoresThem()
    {
        await using var db = await SeedAsync(enabled: true);
        var handler = new UpdateOrganizationFeaturesHandler(db, new PermissionRevision());

        await handler.Handle(new UpdateOrganizationFeaturesCommand(false), default);

        Assert.Equal(2, await db.RolePermissions.CountAsync(p => p.PermissionKey == Key && p.IsGranted));
    }

    [Fact]
    public async Task Matrix_HidesTheRowWhileOff_AndShowsItWhenOn()
    {
        await using var off = await SeedAsync(enabled: false);
        await using var on = await SeedAsync(enabled: true);
        var roles = new FakeRoles("Superadmin", "Supervisor");

        var hidden = await new GetRolePermissionMatrixHandler(off, roles).Handle(new GetRolePermissionMatrixQuery(), default);
        var shown = await new GetRolePermissionMatrixHandler(on, roles).Handle(new GetRolePermissionMatrixQuery(), default);

        Assert.DoesNotContain(hidden.Rows, r => r.PermissionKey == Key);
        Assert.Contains(shown.Rows, r => r.PermissionKey == Key);
    }

    [Fact]
    public async Task UpdatingRolePermissions_IgnoresTheGatedKeyWhileOff()
    {
        await using var db = await SeedAsync(enabled: false);

        await new UpdateRolePermissionsHandler(db, new PermissionRevision()).Handle(
            new UpdateRolePermissionsCommand([new RolePermissionAssignment("Supervisor", Key, true)]), default);

        Assert.False(await db.RolePermissions.AnyAsync(p => p.RoleName == "Supervisor" && p.PermissionKey == Key && p.IsGranted));
    }

    [RequiresPermission(Key)]
    private sealed record GatedRequest : IRequest<string>;

    [Fact]
    public async Task PlatformAdmin_IsRefusedAGatedRequestWhileOff_ButNotWhenOn()
    {
        await using var off = await SeedAsync(enabled: false);
        await using var on = await SeedAsync(enabled: true);
        var admin = new TestUser("pa", KnownRoles.PlatformAdmin);

        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            new AuthorizationBehaviour<GatedRequest, string>(new GrantAll(), admin, new SharedDb(off))
                .Handle(new GatedRequest(), _ => Task.FromResult("ok"), default));
        Assert.Equal("ok", await new AuthorizationBehaviour<GatedRequest, string>(new GrantAll(), admin, new SharedDb(on))
            .Handle(new GatedRequest(), _ => Task.FromResult("ok"), default));
    }

    [Fact]
    public async Task AiOperationSwitches_AreSavedByThePlatformAdminCommand_AndReadBack()
    {
        await using var db = await SeedAsync(enabled: true);
        var handler = new UpdateOrganizationFeaturesHandler(db, new PermissionRevision());

        await handler.Handle(new UpdateOrganizationFeaturesCommand(true, true, true, ["inventory", "bogus", "cycle_count"]), default);

        Assert.Equal(["cycle_count", "inventory"], (await GodrejWMS.Application.Features.Reports.Chat.AiOperations.DisabledAsync(db, default)).Order());

        await handler.Handle(new UpdateOrganizationFeaturesCommand(true, true, true), default);
        Assert.Empty(await GodrejWMS.Application.Features.Reports.Chat.AiOperations.DisabledAsync(db, default));
    }

    private static readonly ConditionalWeakTable<AppDbContext, DbContextOptions<AppDbContext>> OptionsOf = new();

    private static async Task<AppDbContext> SeedAsync(bool enabled)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new AppDbContext(options, new TestUser("seed", "Superadmin"), new Clock());
        OptionsOf.Add(db, options);
        db.OrganizationSettings.Add(new OrganizationSettings { Id = 1, ProductivityAnalysisEnabled = enabled });
        db.RolePermissions.AddRange(
            new RolePermission { RoleName = "Superadmin", PermissionKey = Key, IsGranted = true },
            new RolePermission { RoleName = "Logistic Manager", PermissionKey = Key, IsGranted = true },
            new RolePermission { RoleName = "Superadmin", PermissionKey = PermissionKeys.Reports.View, IsGranted = true });
        await db.SaveChangesAsync();
        return db;
    }

    private sealed class TestUser(string id, params string[] roles) : ICurrentUserService
    {
        public string? UserId { get; } = id;
        public string? UserName => id;
        public IReadOnlyList<string> Roles { get; } = roles;
        public bool IsInRole(string role) => roles.Contains(role);
    }

    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
        public DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    }

    /// <summary>Hands out a fresh context over the same in-memory database, like the real factory does.</summary>
    private sealed class SharedDb(AppDbContext db) : IApplicationDbContextFactory
    {
        public Task<IApplicationDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IApplicationDbContext>(
                new AppDbContext(OptionsOf.TryGetValue(db, out var options) ? options : throw new InvalidOperationException(), new TestUser("factory", "Superadmin"), new Clock()));
    }

    private sealed class FakeRoles(params string[] names) : IRoleManagementService
    {
        public Task<IReadOnlyList<string>> GetAllRoleNamesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(names);
        public Task CreateRoleAsync(string name, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task DeleteRoleAsync(string name, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class GrantAll : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
