namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>What one AI request used and cost. Written by the chat engines; read only by the Platform Admin dashboard and the budget check.</summary>
public sealed record AiUsageRecord(string Feature, string Model, int InputTokens, int OutputTokens, int CacheReadTokens, int CacheWriteTokens,
    int Rounds, int DurationMs, decimal CostUsd, bool Success, string? Error = null);

public interface IAiUsageRecorder
{
    /// <summary>Saves a usage row for the signed-in user. Never throws: recording must not break the chat.</summary>
    Task RecordAsync(AiUsageRecord record, CancellationToken cancellationToken);
}

/// <summary>Something Nexa prepared or ran: <c>Kind</c> is preview, confirm or cancel; <c>Outcome</c> is ok, failed or refused.</summary>
public sealed record AiActionRecord(string Kind, string Action, string Summary, string Outcome, string? Error = null);

public interface IAiActionLogger
{
    /// <summary>Saves a permanent action-log row for the signed-in user, outside any transaction in progress. Never throws.</summary>
    Task LogAsync(AiActionRecord record, CancellationToken cancellationToken);
}
