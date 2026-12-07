using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Brands.Commands;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>Runs only when <c>GODREJWMS_TEST_MYSQL</c> holds a connection string to a SCRATCH MySQL database (it is migrated and written to).
/// The in-memory database used by the other tests cannot roll back, so this is the one place that proves Nexa's preview - the real command run inside a
/// transaction that is always rolled back - really leaves nothing behind on MySQL.</summary>
public sealed class RequiresMySqlFactAttribute : FactAttribute
{
    public RequiresMySqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GODREJWMS_TEST_MYSQL")))
        {
            Skip = "Set GODREJWMS_TEST_MYSQL to a scratch MySQL connection string to run the real-database rollback tests.";
        }
    }
}

public class AiDryRunOnMySqlTests
{
    private sealed class TestUser : ICurrentUserService
    {
        public string? UserId => "ai-dryrun";
        public string? UserName => "ai-dryrun";
        public bool IsInRole(string role) => true;
        public IReadOnlyList<string> Roles => ["Superadmin"];
    }

    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
        public DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    }

    private static AppDbContext NewContext()
    {
        var cs = Environment.GetEnvironmentVariable("GODREJWMS_TEST_MYSQL")!;
        // The same options the application uses (fixed server version, retries, InnoDB interceptor).
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(cs, new MySqlServerVersion(new Version(8, 4, 7)), o => o.EnableRetryOnFailure(3))
            .AddInterceptors(new ForceInnoDbInterceptor()).Options;
        return new AppDbContext(options, new TestUser(), new Clock());
    }

    /// <summary>Dispatches the one command this test needs to its real handler.</summary>
    private sealed class Sender(AppDbContext db) : ISender
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is CreateBrandCommand c)
            {
                return (TResponse)(object)await new CreateBrandHandler(db, new Clock(), new TestUser()).Handle(c, cancellationToken);
            }

            throw new NotSupportedException(request.GetType().Name);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static byte[] Plan(string code) =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { new AiPlanStepDto("create_brand", System.Text.Json.JsonDocument.Parse($$"""{"code":"{{code}}","description":"dry run"}""").RootElement.Clone()) },
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

    private static async Task<int> BrandsWithAsync(string code)
    {
        await using var fresh = NewContext();   // a brand-new connection: sees only what is really committed
        return await fresh.Brands.CountAsync(b => b.Code == code);
    }

    [RequiresMySqlFact]
    public async Task Preview_LeavesNothingBehind_ThenCommitSavesIt_OnRealMySql()
    {
        await using (var setup = NewContext()) await setup.Database.MigrateAsync();
        var code = "DRY" + Guid.NewGuid().ToString("N")[..8];

        await using var db = NewContext();
        var service = new AiImportService(new Sender(db), new EfUnitOfWork(db), db);

        // 1. The preview runs the real create-brand command, reports it would succeed ...
        var preview = await service.PreviewAsync(AiImportKind.Plan, Plan(code), null, default);
        Assert.True(preview.CanConfirm);
        Assert.Contains(code, string.Join(" ", preview.Lines));

        // ... and NOTHING is in the database afterwards (checked from a different connection).
        Assert.Equal(0, await BrandsWithAsync(code));

        // 2. Previewing again is just as clean (the rolled-back transaction left the context usable).
        await service.PreviewAsync(AiImportKind.Plan, Plan(code), null, default);
        Assert.Equal(0, await BrandsWithAsync(code));

        // 3. The real commit saves exactly one.
        await service.CommitAsync(AiImportKind.Plan, Plan(code), null, default);
        Assert.Equal(1, await BrandsWithAsync(code));

        // 4. A plan that fails part-way commits NOTHING: the new brand in step 1 must roll back with the failing step 2.
        var second = "DRY" + Guid.NewGuid().ToString("N")[..8];
        var twoSteps = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            new AiPlanStepDto("create_brand", System.Text.Json.JsonDocument.Parse($$"""{"code":"{{second}}"}""").RootElement.Clone()),
            new AiPlanStepDto("create_aop", System.Text.Json.JsonDocument.Parse("""{"code":""}""").RootElement.Clone()),   // fails validation-by-handler: empty code
        }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        await Assert.ThrowsAnyAsync<Exception>(() => service.CommitAsync(AiImportKind.Plan, twoSteps, null, default));
        Assert.Equal(0, await BrandsWithAsync(second));

        // cleanup of the one committed test row
        await using var cleanup = NewContext();
        cleanup.Brands.RemoveRange(cleanup.Brands.Where(b => b.Code == code));
        await cleanup.SaveChangesAsync();
    }
}
