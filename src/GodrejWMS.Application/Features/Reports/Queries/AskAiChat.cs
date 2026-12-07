using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Chat;
using MediatR;

namespace GodrejWMS.Application.Features.Reports.Queries;

/// <summary>Chat turn: the whole conversation so far (the client holds it) ending with the user's new message.
/// What the assistant can look up is decided per request from the caller's own permissions.</summary>
[RequiresPermission(PermissionKeys.Ai.Chat)]
public sealed record AskAiChatQuery(IReadOnlyList<ChatMessage> Messages) : IRequest<ChatReply>;

public sealed class AskAiChatHandler(IAiChatService chat, IAiToolbox toolbox, IDateTimeProvider clock, IAiUsageLimiter limiter, ICurrentUserService user, IAiAnswerCache? answerCache = null)
    : IRequestHandler<AskAiChatQuery, ChatReply>
{
    public const int MaxMessages = 12;
    public const int MaxCharsPerMessage = 2000;

    public async Task<ChatReply> Handle(AskAiChatQuery request, CancellationToken cancellationToken)
    {
        // Older turns drop off so cost per message stays flat however long the chat runs.
        var messages = request.Messages
            .Where(m => !string.IsNullOrWhiteSpace(m.Text) && m.Role is "user" or "assistant")
            .TakeLast(MaxMessages)
            .Select(m => new ChatMessage(m.Role, m.Text.Length > MaxCharsPerMessage ? m.Text[..MaxCharsPerMessage] : m.Text))
            .ToList();

        // Images cost far more than text, so only the most recent message that carried any keeps them: enough for follow-ups
        // ("now prepare it as an inward") without paying for every photo of the chat on every turn.
        var window = request.Messages.Where(m => !string.IsNullOrWhiteSpace(m.Text) && m.Role is "user" or "assistant").TakeLast(MaxMessages).ToList();
        var withImages = window.FindLastIndex(m => m.Role == "user" && m.Images is { Count: > 0 });
        if (withImages >= 0)
        {
            messages[withImages] = messages[withImages] with { Images = ChatImages.Validate(window[withImages].Images!) };
        }

        // The conversation must start and end with the user.
        while (messages.Count > 0 && messages[0].Role != "user") messages.RemoveAt(0);
        if (messages.Count == 0 || messages[^1].Role != "user")
        {
            throw new ArgumentException("Please type a question first.");
        }

        // The same question asked again moments later is answered from memory: no model call, so no tokens and no message used.
        // Only a fresh single-message question qualifies; a follow-up depends on the conversation. "refresh" asks for a new look.
        var cacheable = answerCache is not null && messages.Count == 1 && messages[0].Images is null && !messages[0].Text.Contains("refresh", StringComparison.OrdinalIgnoreCase)
            && !messages[0].Text.Contains("[Attached file:", StringComparison.Ordinal);
        if (cacheable && answerCache!.TryGet(user.UserId, messages[0].Text, out var age) is { } saved)
        {
            var mins = Math.Max(1, (int)Math.Round(age.TotalMinutes));
            return saved with { Text = saved.Text + $"\n\n*Saved answer from about {mins} minute{(mins == 1 ? "" : "s")} ago. Add the word \"refresh\" to check again.*" };
        }

        if (await limiter.HourlyLimitReachedAsync(user.UserId, user.Roles, cancellationToken) is { } hourly)
        {
            throw new AiAssistantUnavailableException(hourly.Message);
        }

        if (!limiter.TryConsume(user.UserId, "chat"))
        {
            throw new AiAssistantUnavailableException("You've reached today's AI chat limit. Please try again tomorrow.");
        }

        if (!await limiter.BudgetAvailableAsync(cancellationToken))
        {
            throw new AiAssistantUnavailableException("Ask Nexa has used this month's allowance for your organization. Please contact your administrator.");
        }

        toolbox.Reset();
        var reply = await AnswerAsync(messages, cancellationToken);
        if (cacheable && toolbox.LastAnswerReusable && reply.Attachments.All(a => a.Type is "table" or "bar" or "pie"))
        {
            answerCache!.Put(user.UserId, messages[0].Text, reply);
        }

        return reply;
    }

    private async Task<ChatReply> AnswerAsync(List<ChatMessage> messages, CancellationToken cancellationToken)
    {
        var reply = await chat.ChatAsync(messages, toolbox, clock.UtcNow, cancellationToken);
        // The toolbox is reused (one per browser session on the web) and its attachment list is cleared at the start of the next message,
        // so a reply must own a COPY - otherwise every earlier reply would show whatever the latest message produced.
        var (text, suggestions) = ChatSuggestions.Split(reply.Text);
        return reply with { Text = text, Attachments = [.. reply.Attachments], Suggestions = suggestions };
    }
}
