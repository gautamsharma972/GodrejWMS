using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Queries;
using Xunit;

namespace GodrejWMS.Application.Tests;

public class AskAiChatHandlerTests
{
    private sealed class Clock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        public DateOnly Today => new(2026, 12, 2);
    }

    private sealed class Limiter : IAiUsageLimiter
    {
        public bool TryConsume(string? userId, string bucket) => true;
        public Task<bool> BudgetAvailableAsync(CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class User : ICurrentUserService
    {
        public string? UserId => "u1";
        public string? UserName => "t";
        public bool IsInRole(string role) => false;
        public IReadOnlyList<string> Roles => [];
    }

    /// <summary>A toolbox like the real one: one instance reused for every message, a live attachment list, cleared by Reset.</summary>
    private sealed class SharedToolbox : IAiToolbox
    {
        private readonly List<ChatAttachment> _attachments = [];
        public IReadOnlyList<ChatAttachment> Attachments => _attachments;
        public void Add(string title) => _attachments.Add(new ChatAttachment("bar", title));
        public void Reset() => _attachments.Clear();
        public Task<IReadOnlyList<AiToolSpec>> GetToolsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AiToolSpec>>([]);
        public Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken ct) => Task.FromResult("");
    }

    /// <summary>Behaves like the real chat service: returns the toolbox's own live list.</summary>
    private sealed class Chat(string chart) : IAiChatService
    {
        public Task<ChatReply> ChatAsync(IReadOnlyList<ChatMessage> messages, IAiToolbox toolbox, DateTimeOffset now, CancellationToken ct)
        {
            if (chart.Length > 0) ((SharedToolbox)toolbox).Add(chart);
            return Task.FromResult(new ChatReply("answer", toolbox.Attachments));
        }
    }

    private sealed class Seen : IAiChatService
    {
        public IReadOnlyList<ChatMessage> Messages { get; private set; } = [];
        public Task<ChatReply> ChatAsync(IReadOnlyList<ChatMessage> messages, IAiToolbox toolbox, DateTimeOffset now, CancellationToken ct)
        {
            Messages = messages;
            return Task.FromResult(new ChatReply("answer", []));
        }
    }

    private sealed class Cache : IAiAnswerCache
    {
        public int Puts { get; private set; }
        public ChatReply? TryGet(string? userId, string question, out TimeSpan age) { age = default; return null; }
        public void Put(string? userId, string question, ChatReply reply) => Puts++;
    }

    private static ChatImage Png() => new("image/png", Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]));

    [Fact]
    public async Task OnlyTheNewestPhotos_GoToTheModel()
    {
        var chat = new Seen();
        var older = Png();
        var newer = Png();

        await new AskAiChatHandler(chat, new SharedToolbox(), new Clock(), new Limiter(), new User()).Handle(new AskAiChatQuery(
        [
            new ChatMessage("user", "first photo", [older]),
            new ChatMessage("assistant", "a"),
            new ChatMessage("user", "second photo", [newer]),
            new ChatMessage("assistant", "b"),
            new ChatMessage("user", "now prepare it"),
        ]), default);

        Assert.Null(chat.Messages[0].Images);
        Assert.Same(newer, Assert.Single(chat.Messages[2].Images!));
        Assert.Null(chat.Messages[4].Images);
    }

    [Fact]
    public async Task AQuestionAboutAPhoto_IsNeverServedFromTheAnswerCache()
    {
        var cache = new Cache();

        await new AskAiChatHandler(new Seen(), new SharedToolbox(), new Clock(), new Limiter(), new User(), cache)
            .Handle(new AskAiChatQuery([new ChatMessage("user", "what is this", [Png()])]), default);

        Assert.Equal(0, cache.Puts);
    }

    [Fact]
    public void Images_AreRefused_WhenTheContentIsNotThatKindOfImage_OrThereAreTooMany()
    {
        Assert.Single(ChatImages.Validate([Png()]));
        Assert.Throws<ArgumentException>(() => ChatImages.Validate([new ChatImage("image/png", Convert.ToBase64String("%PDF-1.7"u8.ToArray()))]));
        Assert.Throws<ArgumentException>(() => ChatImages.Validate([Png() with { MediaType = "image/jpeg" }]));
        Assert.Throws<ArgumentException>(() => ChatImages.Validate([new ChatImage("image/png", "not base64!")]));
        Assert.Throws<ArgumentException>(() => ChatImages.Validate([Png(), Png(), Png(), Png()]));
        Assert.Throws<ArgumentException>(() => ChatImages.Validate([new ChatImage("image/png", new string('A', ChatImages.MaxBytes * 2))]));
    }

    [Fact]
    public async Task EachReply_KeepsItsOwnAttachments_WhenTheToolboxIsReusedForLaterMessages()
    {
        var toolbox = new SharedToolbox();
        var question = new[] { new ChatMessage("user", "hi") };

        var first = await new AskAiChatHandler(new Chat(""), toolbox, new Clock(), new Limiter(), new User()).Handle(new AskAiChatQuery(question), default);
        var second = await new AskAiChatHandler(new Chat("Inward chart"), toolbox, new Clock(), new Limiter(), new User()).Handle(new AskAiChatQuery(question), default);
        var third = await new AskAiChatHandler(new Chat(""), toolbox, new Clock(), new Limiter(), new User()).Handle(new AskAiChatQuery(question), default);

        Assert.Empty(first.Attachments);                                   // an old reply must not pick up a later chart
        Assert.Equal("Inward chart", Assert.Single(second.Attachments).Title);   // and a reply keeps what it produced
        Assert.Empty(third.Attachments);                                   // a later chat-only reply shows nothing
    }
}
