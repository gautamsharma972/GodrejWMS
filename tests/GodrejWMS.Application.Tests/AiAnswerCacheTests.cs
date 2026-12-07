using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Queries;
using Xunit;

namespace GodrejWMS.Application.Tests;

/// <summary>The same read-only question asked again moments later is answered from memory (no model call, no tokens).</summary>
public class AiAnswerCacheTests
{
    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        public DateOnly Today => new(2026, 12, 2);
    }

    private sealed class Limiter : IAiUsageLimiter
    {
        public int Consumed;
        public bool TryConsume(string? userId, string bucket) { Consumed++; return true; }
        public Task<bool> BudgetAvailableAsync(CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class User(string id) : ICurrentUserService
    {
        public string? UserId => id;
        public string? UserName => "t";
        public bool IsInRole(string role) => false;
        public IReadOnlyList<string> Roles => [];
    }

    private sealed class Toolbox(bool reusable) : IAiToolbox
    {
        public IReadOnlyList<ChatAttachment> Attachments => [];
        public void Reset() { }
        public bool LastAnswerReusable => reusable;
        public Task<IReadOnlyList<AiToolSpec>> GetToolsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AiToolSpec>>([]);
        public Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken ct) => Task.FromResult("");
    }

    private sealed class Chat : IAiChatService
    {
        public int Calls;
        public Task<ChatReply> ChatAsync(IReadOnlyList<ChatMessage> messages, IAiToolbox toolbox, DateTimeOffset now, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ChatReply("answer " + Calls, []));
        }
    }

    private sealed class Cache : IAiAnswerCache
    {
        private readonly Dictionary<string, ChatReply> _items = [];
        private static string K(string? u, string q) => u + "|" + q.Trim().ToLowerInvariant();
        public ChatReply? TryGet(string? userId, string question, out TimeSpan age) { age = TimeSpan.FromMinutes(1); return _items.GetValueOrDefault(K(userId, question)); }
        public void Put(string? userId, string question, ChatReply reply) => _items[K(userId, question)] = reply;
    }

    private static AskAiChatHandler Handler(Chat chat, Cache cache, string user = "u1", bool reusable = true, Limiter? limiter = null) =>
        new(chat, new Toolbox(reusable), new Clock(), limiter ?? new Limiter(), new User(user), cache);

    private static AskAiChatQuery Q(string text) => new([new ChatMessage("user", text)]);

    [Fact]
    public async Task SameQuestionAgain_IsAnsweredFromMemory_WithoutCallingTheModelOrUsingAMessage()
    {
        var chat = new Chat();
        var cache = new Cache();
        var limiter = new Limiter();

        var first = await Handler(chat, cache, limiter: limiter).Handle(Q("stock by warehouse"), default);
        var second = await Handler(chat, cache, limiter: limiter).Handle(Q("Stock by warehouse"), default);

        Assert.Equal(1, chat.Calls);
        Assert.Equal(1, limiter.Consumed);
        Assert.Equal("answer 1", first.Text);
        Assert.StartsWith("answer 1", second.Text);
        Assert.Contains("Saved answer", second.Text);
    }

    [Fact]
    public async Task AnotherUser_NeverGetsSomeoneElsesSavedAnswer()
    {
        var chat = new Chat();
        var cache = new Cache();

        await Handler(chat, cache, "u1").Handle(Q("stock by warehouse"), default);
        await Handler(chat, cache, "u2").Handle(Q("stock by warehouse"), default);

        Assert.Equal(2, chat.Calls);
    }

    [Fact]
    public async Task RefreshAFollowUpOrANonReusableAnswer_AreNeverServedFromMemory()
    {
        var chat = new Chat();
        var cache = new Cache();

        await Handler(chat, cache).Handle(Q("stock by warehouse"), default);
        await Handler(chat, cache).Handle(Q("stock by warehouse, refresh"), default);
        await Handler(chat, cache).Handle(new AskAiChatQuery([new ChatMessage("user", "stock by warehouse"), new ChatMessage("assistant", "x"), new ChatMessage("user", "stock by warehouse")]), default);
        Assert.Equal(3, chat.Calls);

        var chat2 = new Chat();
        var cache2 = new Cache();
        await Handler(chat2, cache2, reusable: false).Handle(Q("export stock"), default);
        await Handler(chat2, cache2, reusable: false).Handle(Q("export stock"), default);
        Assert.Equal(2, chat2.Calls);
    }
}
