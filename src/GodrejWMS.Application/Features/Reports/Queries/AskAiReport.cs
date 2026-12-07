using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Core;
using MediatR;

namespace GodrejWMS.Application.Features.Reports.Queries;

/// <summary>AI Assistant tab: an admin asks a plain-English question; the LLM only ever chooses
/// among the app's existing report queries - a <see cref="ReportKind"/> (Operational Reports) or a
/// named <see cref="AnalyticsToolCatalog"/> entry (Inventory Aging, FIFO-compliance checks, etc.) -
/// and fills in the filter fields. It never generates or runs arbitrary SQL.</summary>
[RequiresPermission(PermissionKeys.Ai.Chat)]
public sealed record AskAiReportQuery(string Question) : IRequest<AiReportAnswer>;

public sealed record AiReportAnswer(string Target, string Reasoning, string Summary,
    IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyDictionary<string, string>> Rows, int TotalCount,
    bool Declined = false);

public sealed class AskAiReportHandler(IAiAssistantService ai, ISender mediator, IDateTimeProvider clock, IPermissionService permissions,
    IAiUsageLimiter limiter, ICurrentUserService user)
    : IRequestHandler<AskAiReportQuery, AiReportAnswer>
{
    public async Task<AiReportAnswer> Handle(AskAiReportQuery request, CancellationToken cancellationToken)
    {
        if (!limiter.TryConsume(user.UserId, "ask"))
        {
            throw new AiAssistantUnavailableException("You've reached today's AI question limit. Please try again tomorrow.");
        }

        if (!await limiter.BudgetAvailableAsync(cancellationToken))
        {
            throw new AiAssistantUnavailableException("Ask Nexa has used this month's allowance for your organization. Please contact your administrator.");
        }

        // Only the targets this user's permissions unlock are ever shown to the model.
        var allowed = await AiReportRunner.AllowedTargetsAsync(permissions, cancellationToken);

        if (allowed.Count == 0)
        {
            return Declined("No AI-assisted reports are available for your role.");
        }

        // Brand-count/list questions are common master-data questions. Route these deterministically
        // so a small local model cannot misclassify "brands" as a Current Stock reference filter.
        var plan = IsBrandMasterQuestion(request.Question) && allowed.Any(t => t.Name == "BrandMaster")
            ? new AiReportPlan("BrandMaster", new ReportFilter(), "The question asks about Brand Master data.")
            : await ai.PlanReportQueryAsync(request.Question, clock.UtcNow, allowed, cancellationToken);

        // The model may decline, and - belt and braces - anything it picks is re-checked against the
        // permission-filtered list here, so a hallucinated or injected target name can never run.
        if (plan.Name.Equals(AiTargetCatalog.Decline, StringComparison.OrdinalIgnoreCase)
            || !allowed.Any(t => t.Name.Equals(plan.Name, StringComparison.OrdinalIgnoreCase)))
        {
            return Declined("I can't help with that for your role. Try asking about reports or queues you have access to.");
        }

        var result = await AiReportRunner.RunAsync(mediator, plan.Name, plan.Filter, 50, cancellationToken);
        var summary = await ai.SummarizeAsync(request.Question, result.Target, result.Rows, result.TotalCount, result.ExtraContext, cancellationToken);
        return new AiReportAnswer(result.Target, plan.Reasoning, summary, result.Columns, result.Rows, result.TotalCount);
    }

    private static AiReportAnswer Declined(string message) =>
        new("", "", message, [], [], 0, Declined: true);

    private static bool IsBrandMasterQuestion(string question)
    {
        var normalized = question.Trim().ToLowerInvariant();
        return normalized.Contains("brand")
            && (normalized.Contains("how many")
                || normalized.Contains("count")
                || normalized.Contains("list")
                || normalized.Contains("configured")
                || normalized.Contains("brand master")
                || normalized is "brands" or "brand");
    }
}
