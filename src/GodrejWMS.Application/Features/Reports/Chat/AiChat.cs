namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>One turn of the conversation. <see cref="Role"/> is "user" or "assistant".</summary>
public sealed record ChatMessage(string Role, string Text, IReadOnlyList<ChatImage>? Images = null);

public sealed record ChatPoint(string Label, decimal Value);

/// <summary>Something rich the assistant produced next to its text. <see cref="Type"/> is "table", "bar", "pie", "download" or "confirm" (an import preview the user must confirm with a button - <see cref="ActionId"/>).</summary>
public sealed record ChatAttachment(string Type, string Title,
    IReadOnlyList<string>? Columns = null, IReadOnlyList<IReadOnlyList<string>>? Rows = null, int TotalCount = 0,
    IReadOnlyList<ChatPoint>? Points = null, string? DownloadId = null, string? FileName = null,
    string? ActionId = null, bool CanConfirm = false);

/// <param name="Suggestions">Up to three follow-up questions the user is likely to ask next (shown as one-tap chips).</param>
public sealed record ChatReply(string Text, IReadOnlyList<ChatAttachment> Attachments, IReadOnlyList<string>? Suggestions = null);

/// <summary>A tool the model may call. <see cref="SchemaJson"/> is a JSON-Schema "object" for its arguments.</summary>
public sealed record AiToolSpec(string Name, string Description, string SchemaJson);

/// <summary>The tools one chat request may use. Scoped per request: it remembers the results the model fetched
/// (so it can chart or export them by id) and collects the attachments to return. No tool saves data (preview_import only previews; saving needs the user's Confirm button) and
/// re-checks the caller's permissions itself - the model's say-so is never trusted.</summary>
public interface IAiToolbox
{
    Task<IReadOnlyList<AiToolSpec>> GetToolsAsync(CancellationToken cancellationToken);

    /// <summary>Runs a tool and returns text for the model. Failures come back as text so the model can recover; they never throw.</summary>
    Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken cancellationToken);

    IReadOnlyList<ChatAttachment> Attachments { get; }

    /// <summary>Forgets fetched results, attachments and cached permissions. Called at the start of every chat message: in the
    /// web app one scope lives for the whole browser circuit, so without this a new answer would carry the previous ones.</summary>
    void Reset();

    /// <summary>True when the answer to the last message only read data (no file, no confirmation card, no error), so repeating the same
    /// question a moment later may reuse it. Defaults to false so a toolbox that does not track this is never cached.</summary>
    bool LastAnswerReusable => false;
}

/// <summary>Short-lived memory of finished answers, so the same question asked again within a couple of minutes costs no tokens.
/// Per user (never shared across people, so permissions can never leak) and only for single-message, read-only answers.</summary>
public interface IAiAnswerCache
{
    ChatReply? TryGet(string? userId, string question, out TimeSpan age);

    void Put(string? userId, string question, ChatReply reply);
}

/// <summary>The engine that talks to the model and drives the tool loop.</summary>
public interface IAiChatService
{
    Task<ChatReply> ChatAsync(IReadOnlyList<ChatMessage> messages, IAiToolbox toolbox, DateTimeOffset now, CancellationToken cancellationToken);
}

public sealed record AiDownload(string FileName, string ContentType, byte[] Bytes);

/// <summary>Short-lived storage for generated files, bound to the user who asked for them.</summary>
public interface IAiDownloadStore
{
    string Put(string userId, string fileName, string contentType, byte[] bytes);

    AiDownload? Get(string userId, string id);
}
