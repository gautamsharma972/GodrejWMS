using System.Reflection;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Behaviours;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.PlatformAdmin.AiUsage;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Commands;
using GodrejWMS.Application.Features.Reports.Queries;
using MediatR;
using Xunit;

namespace GodrejWMS.Application.Tests;

/// <summary>The AI usage / cost dashboard and budget are for the Platform Admin ONLY, and Nexa's actions leave a permanent record.</summary>
public class AiTelemetryTests
{
    public static IEnumerable<object[]> PlatformAdminOnlyRequests() =>
    [
        [typeof(GetAiUsageDashboardQuery)], [typeof(GetAiActionLogQuery)], [typeof(UpdateAiBudgetCommand)],
    ];

    [Theory]
    [MemberData(nameof(PlatformAdminOnlyRequests))]
    public void EveryUsageRequest_IsMarkedPlatformAdminOnly(Type request)
    {
        var rule = Assert.Single(request.GetCustomAttributes<RequiresRoleAttribute>());
        Assert.Equal([KnownRoles.PlatformAdmin], rule.AnyOf);
        Assert.Empty(request.GetCustomAttributes<RequiresPermissionAttribute>());   // never grantable through the role matrix
    }

    private sealed class Perms : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);   // everything granted
    }

    private sealed class User(params string[] roles) : ICurrentUserService
    {
        public string? UserId => "u1";
        public string? UserName => "t";
        public bool IsInRole(string role) => roles.Contains(role);
        public IReadOnlyList<string> Roles => roles;
    }

    [Theory]
    [InlineData(KnownRoles.Superadmin)]
    [InlineData("Head Supervisor")]
    [InlineData("Supervisor")]
    [InlineData("Office Staff")]
    public async Task ClientUsers_EvenWithEveryPermission_AreRefusedByThePipeline(string role)
    {
        // The same behaviour that guards every request in the app, fed a user holding EVERY permission but not the Platform Admin role.
        var behaviour = new AuthorizationBehaviour<GetAiUsageDashboardQuery, string>(new Perms(), new User(role), null!);
        var ran = false;

        await Assert.ThrowsAsync<ForbiddenAccessException>(() => behaviour.Handle(new GetAiUsageDashboardQuery(), _ => { ran = true; return Task.FromResult("data"); }, default));
        Assert.False(ran);
    }

    [Fact]
    public async Task PlatformAdmin_IsAllowedThrough()
    {
        var behaviour = new AuthorizationBehaviour<GetAiUsageDashboardQuery, string>(new Perms(), new User(KnownRoles.PlatformAdmin), null!);

        Assert.Equal("data", await behaviour.Handle(new GetAiUsageDashboardQuery(), _ => Task.FromResult("data"), default));
    }

    // ---- budget ----

    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        public DateOnly Today => new(2026, 12, 2);
    }

    private sealed class Limiter(bool budget) : IAiUsageLimiter
    {
        public bool TryConsume(string? userId, string bucket) => true;
        public Task<bool> BudgetAvailableAsync(CancellationToken ct) => Task.FromResult(budget);
    }

    private sealed class Chat : IAiChatService
    {
        public bool Called { get; private set; }
        public Task<ChatReply> ChatAsync(IReadOnlyList<ChatMessage> messages, IAiToolbox toolbox, DateTimeOffset now, CancellationToken ct)
        {
            Called = true;
            return Task.FromResult(new ChatReply("ok", []));
        }
    }

    private sealed class Toolbox : IAiToolbox
    {
        public IReadOnlyList<ChatAttachment> Attachments => [];
        public void Reset() { }
        public Task<IReadOnlyList<AiToolSpec>> GetToolsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AiToolSpec>>([]);
        public Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken ct) => Task.FromResult("");
    }

    [Fact]
    public async Task WhenTheMonthlyBudgetIsUsedUp_NexaStopsBeforeCallingTheModel()
    {
        var chat = new Chat();
        var handler = new AskAiChatHandler(chat, new Toolbox(), new Clock(), new Limiter(budget: false), new User());

        var ex = await Assert.ThrowsAsync<AiAssistantUnavailableException>(() => handler.Handle(new AskAiChatQuery([new ChatMessage("user", "hi")]), default));

        Assert.Contains("allowance", ex.Message);
        Assert.False(chat.Called);
    }

    [Fact]
    public async Task WithinBudget_NexaAnswers()
    {
        var chat = new Chat();

        var reply = await new AskAiChatHandler(chat, new Toolbox(), new Clock(), new Limiter(budget: true), new User()).Handle(new AskAiChatQuery([new ChatMessage("user", "hi")]), default);

        Assert.True(chat.Called);
        Assert.Equal("ok", reply.Text);
    }

    // ---- action log ----

    [Fact]
    public async Task ConfirmAndCancel_AreLogged_IncludingTheOnesThatFail()
    {
        var log = new AiToolboxTests.FakeActionLog();
        var actions = new Actions();
        var uploads = new Uploads();
        var ok = actions.Create("u1", new AiPendingAction(AiImportKind.Plan, "f", null, "Create new records"));
        var bad = actions.Create("u1", new AiPendingAction(AiImportKind.Plan, "f", null, "Create new records"));
        var cancel = actions.Create("u1", new AiPendingAction(AiImportKind.Plan, "f", null, "Create new records"));

        await new ConfirmAiActionHandler(actions, uploads, new Imports(fail: false), new User(), log).Handle(new ConfirmAiActionCommand(ok), default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ConfirmAiActionHandler(actions, uploads, new Imports(fail: true), new User(), log).Handle(new ConfirmAiActionCommand(bad), default));
        await new CancelAiActionHandler(actions, new User(), log).Handle(new CancelAiActionCommand(cancel), default);
        await Assert.ThrowsAsync<AiAssistantUnavailableException>(() => new ConfirmAiActionHandler(actions, uploads, new Imports(false), new User(), log).Handle(new ConfirmAiActionCommand("gone"), default));

        Assert.Equal(["confirm:ok", "confirm:failed", "cancel:ok", "confirm:refused"], log.Records.Select(r => $"{r.Kind}:{r.Outcome}"));
        Assert.Contains("boom", log.Records[1].Error);
    }

    private sealed class Actions : IAiActionStore
    {
        private readonly Dictionary<string, AiPendingAction> _items = [];
        public string Create(string userId, AiPendingAction action) { var id = "a" + (_items.Count + 1); _items[id] = action; return id; }
        public AiPendingAction? Take(string userId, string id) => _items.Remove(id, out var a) ? a : null;
        public void Discard(string userId, string id) => Take(userId, id);
    }

    private sealed class Uploads : IAiUploadStore
    {
        public string Put(string userId, string fileName, byte[] bytes) => "u";
        public AiUpload? Get(string userId, string id) => new("f.json", [1]);
    }

    private sealed class Imports(bool fail) : IAiImportService
    {
        public Task<AiImportPreview> PreviewAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListMastersAsync(string kind, string? search, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiImportPreview> CommitAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct) =>
            fail ? throw new InvalidOperationException("boom") : Task.FromResult(new AiImportPreview("Done", ["saved"], 0, true));
    }

    [Fact]
    public async Task PreviewsAndRefusedPreviews_AreLogged()
    {
        var perms = new GrantedPerms(PermissionKeys.Ai.Imports, PermissionKeys.Masters.Create);
        var log = new AiToolboxTests.FakeActionLog();
        var box = new AiToolbox(null!, perms, null!, null!, new User(), new PreviewImports(), new Uploads(), new Actions(), null!, log);

        await box.ExecuteAsync("preview_plan", """{"steps":[{"type":"create_brand","code":"GFAN"}]}""", default);
        await box.ExecuteAsync("preview_plan", """{"steps":[{"type":"create_brand"}]}""", default);   // missing code -> refused

        Assert.Equal(["preview:ok", "preview:refused"], log.Records.Select(r => $"{r.Kind}:{r.Outcome}"));
        Assert.StartsWith("plan: create_brand", log.Records[0].Action);
    }

    private sealed class GrantedPerms(params string[] granted) : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(granted.Contains(permissionKey));
    }

    private sealed class PreviewImports : IAiImportService
    {
        public Task<AiImportPreview> PreviewAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct) =>
            Task.FromResult(new AiImportPreview("Create new records", ["Will create brand 'GFAN'."], 0, true));
        public Task<AiImportPreview> CommitAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListMastersAsync(string kind, string? search, CancellationToken ct) => throw new NotSupportedException();
    }
}
