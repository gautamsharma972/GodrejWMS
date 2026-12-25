using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Infrastructure.Identity;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace GodrejWMS.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' was not found in configuration.");

        // A fixed server version (rather than ServerVersion.AutoDetect) avoids opening a
        // connection just to configure the DbContext — important for `dotnet ef migrations add`,
        // which must work with no MySQL server running yet. Adjust if your MySQL server differs.
        var serverVersion = new MySqlServerVersion(new Version(8, 4, 7));

        void ConfigureDbContext(DbContextOptionsBuilder options) =>
            options.UseMySql(connectionString, serverVersion, mySqlOptions =>
                    mySqlOptions.EnableRetryOnFailure(maxRetryCount: 3))
                .AddInterceptors(new ForceInnoDbInterceptor());

        services.AddDbContext<AppDbContext>(ConfigureDbContext);
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        // A separate factory (not the scoped AppDbContext above) for read-only checks that run
        // from Blazor components (e.g. PermissionService) - those can fire concurrently with
        // whatever DbContext operation the page's own handler is awaiting on the shared scoped
        // instance, and EF Core forbids two concurrent operations on one DbContext. Giving these
        // their own short-lived context sidesteps that race entirely. Built directly from a fresh
        // DbContextOptionsBuilder per call (not DI-resolved DbContextOptions<AppDbContext>, which
        // is registered Scoped by AddDbContext and can't be consumed by this Singleton factory).
        services.AddSingleton<IApplicationDbContextFactory>(_ =>
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            ConfigureDbContext(builder);
            return new ApplicationDbContextFactory(builder.Options);
        });

        services.AddIdentity<ApplicationUser, IdentityRole>(options =>
            {
                options.SignIn.RequireConfirmedAccount = false;
                options.Password.RequiredLength = 10;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.User.RequireUniqueEmail = true;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        services.AddScoped<IDateTimeProvider, DateTimeProvider>();
        services.AddScoped<IExcelService, ClosedXmlExcelService>();
        services.AddScoped<IUserManagementService, UserManagementService>();
        services.AddScoped<IRoleManagementService, RoleManagementService>();
        services.AddScoped<IUserDisplayNameService, UserDisplayNameService>();
        services.AddScoped<IPalletAllocationService, PalletAllocationService>();
        services.AddScoped<IPulloutAllocationService, PulloutAllocationService>();
        services.AddScoped<IInventoryMovementService, InventoryMovementService>();
        services.Configure<GodrejWMS.Application.Common.PickingOptions>(configuration.GetSection("Picking"));
        services.Configure<GodrejWMS.Application.Common.PalletizationOptions>(configuration.GetSection("Palletization"));
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<IVirtualLocationService, VirtualLocationService>();
        services.AddScoped<IGitLocationService, GitLocationService>();
        services.AddScoped<IStockPostingService, StockPostingService>();
        services.AddScoped<ILogArchiveReader, FileSystemLogArchiveReader>();

        services.Configure<AiOptions>(configuration.GetSection("Ai"));
        services.AddMemoryCache();
        // Ai:Provider picks the engine. Default stays "Ollama" (local, free, nothing leaves the server);
        // "Claude" uses the hosted API and needs ANTHROPIC_API_KEY (or Ai:ApiKey from a secret store).
        var provider = configuration["Ai:Provider"];
        if (string.Equals(provider, "Claude", StringComparison.OrdinalIgnoreCase))
        {
            services.AddScoped<IAiAssistantService, ClaudeAiAssistantService>();
            services.AddScoped<IAiChatService, ClaudeChatService>();
        }
        else if (string.Equals(provider, "OpenAI", StringComparison.OrdinalIgnoreCase))
        {
            // Chat only: the one-shot report picker is replaced by AI Chat.
            services.AddScoped<IAiAssistantService, UnavailableAssistantService>();
            services.AddHttpClient<IAiChatService, OpenAiChatService>(client =>
            {
                client.BaseAddress = new Uri("https://api.openai.com/");
                client.Timeout = TimeSpan.FromSeconds(120);
            });
        }
        else
        {
            services.AddHttpClient<IAiAssistantService, OllamaAiAssistantService>((sp, client) =>
            {
                var baseUrl = sp.GetRequiredService<IOptions<AiOptions>>().Value.OllamaBaseUrl;
                client.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
                client.Timeout = TimeSpan.FromSeconds(60);
            });
            // AI Chat runs on the same local server, through the identical toolbox (permissions, previews, Confirm).
            services.AddHttpClient<IAiChatService, OllamaChatService>((sp, client) =>
            {
                var baseUrl = sp.GetRequiredService<IOptions<AiOptions>>().Value.OllamaBaseUrl;
                client.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
                client.Timeout = TimeSpan.FromSeconds(300);
            });
        }

        services.AddSingleton<IAiDownloadStore, AiDownloadStore>();
        services.AddSingleton<IAiAnswerCache, AiAnswerCache>();
        services.AddScoped<IAiUsageLimiter, AiUsageLimiter>();
        services.AddScoped<IAiUsageRecorder, AiUsageRecorder>();
        services.AddScoped<IAiActionLogger, AiActionLogger>();
        services.AddSingleton<IAiScheduleClock, AiScheduleClock>();
        services.AddSingleton<IAiUploadStore, AiUploadStore>();
        services.AddSingleton<IAiActionStore, AiActionStore>();

        return services;
    }
}
