using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Permissions;
using MediatR;

namespace GodrejWMS.Application.Features.Reports.Core;

public sealed record AiReportResult(string Target, IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, string>> Rows, int TotalCount, string? ExtraContext);

/// <summary>Shared by the one-shot assistant and the chat: which targets a user may use, and how to run one.
/// Nothing here trusts the caller (or the model) - the target is looked up in the permission-filtered list first.</summary>
public static class AiReportRunner
{
    /// <summary>The catalog entries unlocked by the caller's permissions. Each permission is checked once.</summary>
    public static async Task<IReadOnlyList<AiTarget>> AllowedTargetsAsync(IPermissionService permissions, CancellationToken cancellationToken)
    {
        var granted = new Dictionary<string, bool>();
        var allowed = new List<AiTarget>();
        foreach (var target in AiTargetCatalog.All)
        {
            var ok = false;
            foreach (var key in target.AnyOfPermissions)
            {
                if (!granted.TryGetValue(key, out var has))
                {
                    has = await permissions.HasPermissionAsync(key, cancellationToken);
                    granted[key] = has;
                }

                if (has) { ok = true; break; }
            }

            if (ok) allowed.Add(target);
        }

        return allowed;
    }

    /// <summary>Runs one report/analytics target. <paramref name="pageSize"/> bounds the unified Operational Reports page.</summary>
    public static async Task<AiReportResult> RunAsync(ISender mediator, string targetName, ReportFilter filter, int pageSize,
        CancellationToken cancellationToken)
    {
        if (Enum.TryParse<ReportKind>(targetName, ignoreCase: true, out var kind) && Enum.IsDefined(kind))
        {
            var page = await mediator.Send(
                new GetOperationalReportQuery(kind, NormalizeOperationalFilter(kind, filter), 1, pageSize, "reference", false), cancellationToken);
            var (columns, rows) = AiResultFlattener.FlattenReportRows(page.Items);
            return new AiReportResult(kind.ToString(), columns, rows, page.TotalCount, null);
        }

        var tool = AnalyticsToolCatalog.Tools.FirstOrDefault(t => t.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase))
            ?? throw new AiAssistantUnavailableException($"The AI assistant picked an unrecognized report (\"{targetName}\"). Try rephrasing the question.");

        var raw = await mediator.Send(tool.CreateRequest(filter.From, filter.To, filter.Search), cancellationToken)
            ?? throw new AiAssistantUnavailableException("That report returned no data.");
        var (toolColumns, toolRows) = AiResultFlattener.FlattenAnalyticsRows(tool.ExtractRows(raw));
        return new AiReportResult(tool.Name, toolColumns, toolRows, toolRows.Count, tool.ExtraContext?.Invoke(raw));
    }

    private static ReportFilter NormalizeOperationalFilter(ReportKind kind, ReportFilter filter)
    {
        if (kind is not (ReportKind.Capacity or ReportKind.AvailableLocations or ReportKind.RackStock
            or ReportKind.RackLevel or ReportKind.ZoneStock))
        {
            return filter;
        }

        // Capacity/location reports have no transaction date, status, user, reference, SKU or PKM.
        // Models occasionally populate those fields anyway, and EF then attempts to filter projected
        // constant/null columns. Retain only meaningful filters.
        return new ReportFilter(
            WarehouseId: filter.WarehouseId,
            Search: filter.Search,
            Location: filter.Location,
            Zone: filter.Zone,
            Rack: filter.Rack,
            Column: filter.Column,
            Level: filter.Level);
    }
}
