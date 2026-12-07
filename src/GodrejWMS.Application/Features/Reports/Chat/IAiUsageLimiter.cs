namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>Per-user daily cap on AI requests, so a hosted model's cost stays predictable. One shared rule for web and mobile.</summary>
public interface IAiUsageLimiter
{
    /// <summary>Counts one request in <paramref name="bucket"/> ("ask" or "chat"); false when today's cap is already used up.</summary>
    bool TryConsume(string? userId, string bucket);

    /// <summary>False once the organization's monthly AI budget (set by a Platform Admin) is used up. Always true when no budget is set.</summary>
    Task<bool> BudgetAvailableAsync(CancellationToken cancellationToken);

    /// <summary>The hourly message cap for this user's roles when they have already used it up (so the message must be refused), else null.
    /// The caps are set per role by a Platform Admin; the default is "no cap".</summary>
    Task<AiHourlyLimitHit?> HourlyLimitReachedAsync(string? userId, IReadOnlyCollection<string> roles, CancellationToken cancellationToken) =>
        Task.FromResult<AiHourlyLimitHit?>(null);
}

/// <summary>An exhausted hourly cap: how many messages are allowed an hour, and when the oldest counted one drops out of the hour.</summary>
public sealed record AiHourlyLimitHit(int Limit, TimeSpan RetryIn)
{
    public string Message => $"You've reached your role's limit of {Limit} Ask Nexa message{(Limit == 1 ? "" : "s")} per hour. Please try again in about {Math.Max(1, (int)Math.Ceiling(RetryIn.TotalMinutes))} minute(s).";
}
