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
