namespace GodrejWMS.Domain.Entities;

/// <summary>One AI request made on behalf of a user (a chat message, or one call of the older ask feature): what it cost and whether it worked.
/// Read only by the Platform Admin usage dashboard and the monthly budget check - never by client users.</summary>
public class AiUsageLog
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string? UserId { get; set; }
    public string? UserName { get; set; }
    /// <summary>chat, ask-route, ask-summary or scheduled.</summary>
    public string Feature { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int CacheReadTokens { get; set; }
    public int CacheWriteTokens { get; set; }
    /// <summary>Model calls it took (a chat message may use several tool rounds).</summary>
    public int Rounds { get; set; }
    public int DurationMs { get; set; }
    /// <summary>Estimated from the token counts and the configured price list, in US dollars.</summary>
    public decimal CostUsd { get; set; }
    public bool Success { get; set; }
    public string? Error { get; set; }
}

/// <summary>A permanent record of something Nexa prepared or ran on a user's behalf: previews, confirmations and cancellations.</summary>
public class AiActionLog
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string? UserId { get; set; }
    public string? UserName { get; set; }
    /// <summary>preview, confirm or cancel.</summary>
    public string Kind { get; set; } = string.Empty;
    /// <summary>What it was, e.g. the plan step types or the import kind.</summary>
    public string Action { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    /// <summary>ok, failed or refused.</summary>
    public string Outcome { get; set; } = string.Empty;
    public string? Error { get; set; }
}

/// <summary>A report a user asked Nexa to run for them on a schedule (e.g. "pending pullouts every weekday at 8"). It runs as that user, with their permissions.</summary>
public class AiScheduledReport
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string Title { get; set; } = string.Empty;
    /// <summary>The report/analytics target name (see the Ask Nexa report list).</summary>
    public string Target { get; set; } = string.Empty;
    /// <summary>Optional search text for the report.</summary>
    public string? Search { get; set; }
    /// <summary>Optional: only the last N days (relative to each run).</summary>
    public int? RangeDays { get; set; }
    /// <summary>Bit 0 = Monday ... bit 6 = Sunday.</summary>
    public int DaysMask { get; set; }
    /// <summary>Minutes after midnight, in the organization's schedule time zone.</summary>
    public int TimeMinutes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset NextRunAt { get; set; }
}

/// <summary>One run of a scheduled report: the result is kept (first rows) so the owner can open it later.</summary>
public class AiScheduledRun
{
    public long Id { get; set; }
    public int AiScheduledReportId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public DateTimeOffset RanAt { get; set; }
    public bool Success { get; set; }
    public string? Error { get; set; }
    public int TotalRows { get; set; }
    /// <summary>JSON: { columns: [...], rows: [[...]] } - at most 200 rows.</summary>
    public string? ResultJson { get; set; }
}
