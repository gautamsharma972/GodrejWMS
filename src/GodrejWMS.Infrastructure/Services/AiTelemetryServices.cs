using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GodrejWMS.Infrastructure.Services;

/// <summary>Estimated cost of a model call from its token counts. Built-in list prices (USD per million tokens) can be overridden in configuration
/// (<c>Ai:Prices</c>); an unknown model falls back to Sonnet pricing so cost is never under-reported. Cache reads cost 10% of input, cache writes 125%.</summary>
public static class AiPricing
{
    private static readonly Dictionary<string, (decimal In, decimal Out)> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude-haiku-5-5"] = (0.10m, 0.50m),
        ["claude-sonnet-5-5"] = (2.00m, 10.00m),
        ["claude-sonnet-5"] = (2.00m, 10.00m),
        ["claude-opus-5-5"] = (4.00m, 20.00m),
        ["claude-fable-5-2"] = (8.00m, 40.00m),
        ["gpt-5.4"] = (2.50m, 15.00m),      // indicative: check against OpenAI's current price list
        ["gpt-5.5"] = (5.00m, 30.00m),
    };

    public static decimal Cost(AiOptions options, string model, int input, int output, int cacheRead, int cacheWrite, bool inputIncludesCached = false)
    {
        var (pin, pout) = options.Prices.TryGetValue(model, out var p) ? (p.Input, p.Output)
            : Defaults.TryGetValue(model.Split('-').Length > 4 ? string.Join('-', model.Split('-').Take(4)) : model, out var d) ? d : (2.00m, 10.00m);
        // OpenAI reports cached tokens as part of the input count; Anthropic reports them separately.
        var fresh = inputIncludesCached ? Math.Max(0, input - cacheRead) : input;
        return (fresh * pin + cacheRead * pin * 0.10m + cacheWrite * pin * 1.25m + output * pout) / 1_000_000m;
    }
}

public sealed class AiUsageRecorder(IApplicationDbContextFactory factory, ICurrentUserService user, IDateTimeProvider clock, ILogger<AiUsageRecorder> logger) : IAiUsageRecorder
{
    public async Task RecordAsync(AiUsageRecord r, CancellationToken cancellationToken)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            db.AiUsageLogs.Add(new AiUsageLog
            {
                OccurredAt = clock.UtcNow, UserId = user.UserId, UserName = user.UserName, Feature = r.Feature, Model = r.Model,
                InputTokens = r.InputTokens, OutputTokens = r.OutputTokens, CacheReadTokens = r.CacheReadTokens, CacheWriteTokens = r.CacheWriteTokens,
                Rounds = r.Rounds, DurationMs = r.DurationMs, CostUsd = r.CostUsd, Success = r.Success, Error = r.Error is { Length: > 500 } e ? e[..500] : r.Error,
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record AI usage");   // never break the chat over bookkeeping
        }
    }
}

public sealed class AiActionLogger(IApplicationDbContextFactory factory, ICurrentUserService user, IDateTimeProvider clock, ILogger<AiActionLogger> logger) : IAiActionLogger
{
    public async Task LogAsync(AiActionRecord r, CancellationToken cancellationToken)
    {
        try
        {
            // A separate context: a preview's own transaction is rolled back, and this record must survive that.
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            db.AiActionLogs.Add(new AiActionLog
            {
                OccurredAt = clock.UtcNow, UserId = user.UserId, UserName = user.UserName, Kind = r.Kind,
                Action = r.Action.Length > 300 ? r.Action[..300] : r.Action,
                Summary = r.Summary.Length > 4000 ? r.Summary[..4000] : r.Summary, Outcome = r.Outcome,
                Error = r.Error is { Length: > 1000 } e ? e[..1000] : r.Error,
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not write the AI action log");
        }
    }
}

public sealed class AiScheduleClock(IOptions<AiOptions> options, ILogger<AiScheduleClock> logger) : IAiScheduleClock
{
    private TimeZoneInfo? _zone;

    public TimeZoneInfo Zone => _zone ??= Find();

    private TimeZoneInfo Find()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(options.Value.ScheduleTimeZone); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            logger.LogWarning("Schedule time zone '{Zone}' was not found; scheduled reports will use UTC.", options.Value.ScheduleTimeZone);
            return TimeZoneInfo.Utc;
        }
    }
}
