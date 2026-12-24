using GodrejWMS.Infrastructure.Identity;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>Edit User on the web: the service lives as long as the browser connection, while other screens or the API change the same
/// user in between (password reset, login). A save must not fail with "Optimistic concurrency failure, object has been modified".</summary>
public class UserManagementServiceTests
{
    [Fact]
    public async Task EditUser_AfterTheUserWasChangedElsewhere_SavesWithoutAConcurrencyFailure()
    {
        var database = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => TestDbContextFactory.Create(database));
        services.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<AppDbContext>();
        await using var provider = services.BuildServiceProvider();

        // The web page's long-lived scope.
        await using var page = provider.CreateAsyncScope();
        var users = new UserManagementService(page.ServiceProvider.GetRequiredService<IServiceScopeFactory>());
        await using (var setup = provider.CreateAsyncScope())
        {
            var manager = setup.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await manager.CreateAsync(new ApplicationUser { UserName = "supervisor1@godrejwms", Email = "supervisor1@godrejwms", FullName = "Supervisor 1", IsActive = true })).Succeeded);
        }

        var id = (await users.ListAllUsersAsync(default)).Single().UserId;
        Assert.NotNull(await users.GetUserAsync(id, default)); // the page has loaded the user

        // Someone else changes the user (another request, the API, a login): its ConcurrencyStamp moves on.
        await using (var other = provider.CreateAsyncScope())
        {
            var manager = other.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await manager.UpdateSecurityStampAsync((await manager.FindByIdAsync(id))!);
        }

        await users.UpdateUserAsync(id, "supervisor1@godrejwms", "Supervisor-1", default);

        Assert.Equal("Supervisor-1", (await users.GetUserAsync(id, default))!.FullName);
    }
}
