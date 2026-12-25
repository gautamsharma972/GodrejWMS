using System.Globalization;
using System.Text;
using System.Text.Json;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Core;
using MediatR;

namespace GodrejWMS.Application.Features.Reports.Chat;

public sealed class AiToolbox(ISender mediator, IPermissionService permissions, IExcelService excel,
    IAiDownloadStore downloads, ICurrentUserService user, IAiImportService imports, IAiUploadStore uploads,
    IAiActionStore actions, IWarehouseAccessService warehouses, IAiActionLogger actionLog, IApplicationDbContext? db = null) : IAiToolbox
{
    /// <summary>Rows of a result handed to the model. The whole result stays server-side for tables, charts and exports.</summary>
    public const int RowsToModel = 40;
    /// <summary>Rows kept server-side per result for tables, charts and exports (the API allows 10,000 per page).</summary>
    private const int ReportPageSize = 5000;

    private readonly Dictionary<string, AiReportResult> _results = [];
    private readonly List<ChatAttachment> _attachments = [];
    private IReadOnlyList<AiTarget>? _allowed;
    private IReadOnlyList<AiStepDef>? _steps;

    public IReadOnlyList<ChatAttachment> Attachments => _attachments;

    public void Reset()
    {
        _results.Clear();
        _attachments.Clear();
        _allowed = null;
        _steps = null;
        _notReusable = false;
    }

    private bool _notReusable;

    public bool LastAnswerReusable => !_notReusable;

    private async Task<IReadOnlyList<AiTarget>> AllowedAsync(CancellationToken ct) =>
        _allowed ??= await AiReportRunner.AllowedTargetsAsync(permissions, ct);

    public async Task<IReadOnlyList<AiToolSpec>> GetToolsAsync(CancellationToken cancellationToken)
    {
        var allowed = await AllowedAsync(cancellationToken);
        var tools = new List<AiToolSpec>();
        if (allowed.Count == 0)
        {
            await AddImportToolsAsync(tools, cancellationToken);
            return tools;
        }

        var catalog = string.Join('\n', allowed.Select(t => $"- {t.Name}: {t.Description}"));
        tools.Add(new AiToolSpec("run_report",
            "Fetch live data from one report of the portal. Returns a result_id, the total row count, the columns and the first rows. " +
            "Use only the filters the user clearly stated. Available reports:\n" + catalog,
            Schema(new
            {
                report = new { type = "string", @enum = allowed.Select(t => t.Name).ToArray() },
                search = Str(), location = Str(), zone = Str(), rack = Str(), design = Str(), status = Str(), reference = Str(),
                sku = new { type = "integer", description = "Material number" },
                pkm = new { type = "integer", description = "Manufacturing month as yyyyMM" },
                from_date = new { type = "string", description = "yyyy-MM-dd" },
                to_date = new { type = "string", description = "yyyy-MM-dd" },
            }, ["report"])));

        tools.Add(new AiToolSpec("show_table",
            "Show a fetched result to the user as a table. Use when the user asked to see rows or a list.",
            Schema(new
            {
                result_id = Str(), title = Str(),
                columns = new { type = "array", items = new { type = "string" }, description = "Subset of columns to show; omit for all." },
                max_rows = new { type = "integer", description = "Default 25, at most 100." },
            }, ["result_id", "title"])));

        tools.Add(new AiToolSpec("show_chart",
            "Draw a bar or pie chart from a fetched result: values in value_column are summed per label_column and the top groups are shown. " +
            "Omit value_column to count rows instead.",
            Schema(new
            {
                result_id = Str(), title = Str(),
                chart = new { type = "string", @enum = new[] { "bar", "pie" } },
                label_column = Str(), value_column = Str(),
                top_n = new { type = "integer", description = "Default 10, at most 20." },
            }, ["result_id", "title", "chart", "label_column"])));

        tools.Add(new AiToolSpec("aggregate",
            "BUILD A CUSTOM REPORT from a result you already fetched with run_report (no SQL, only data this user may see): group rows by one to three columns and " +
            "calculate count / sum / avg / min / max of numeric columns, sorted and limited. Use it when no ready-made report answers the question, e.g. picks per user, " +
            "boxes per day, stock per zone. Returns a NEW result_id you can pass to show_table, show_chart or export_file. Columns are those of the source result; " +
            "use 'Day' (yyyy-MM-dd) to group by date.",
            Schema(new
            {
                result_id = Str(), title = Str(),
                group_by = new { type = "array", items = new { type = "string" }, description = "1 to 3 column names" },
                measures = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new
                        {
                            op = new { type = "string", @enum = new[] { "count", "sum", "avg", "min", "max" } },
                            column = new { type = "string", description = "Numeric column; not needed for count" },
                        },
                        required = new[] { "op" },
                    },
                },
                sort_by = new { type = "string", description = "A group column or measure label like 'sum of Quantity'. Default: the first measure." },
                descending = new { type = "boolean", description = "Default true" },
                limit = new { type = "integer", description = "Rows to keep, default 50, at most 500" },
            }, ["result_id", "title", "group_by", "measures"])));

        if (await permissions.HasPermissionAsync(PermissionKeys.Reports.Export, cancellationToken))
        {
            tools.Add(new AiToolSpec("export_file",
                "Create a downloadable Excel (xlsx) or CSV file with ALL rows of a fetched result. Use when the user asks to export, download or save.",
                Schema(new
                {
                    result_id = Str(),
                    format = new { type = "string", @enum = new[] { "xlsx", "csv" } },
                    file_name = new { type = "string", description = "Without extension." },
                }, ["result_id", "format"])));
        }

        await AddImportToolsAsync(tools, cancellationToken);
        return tools;
    }

    /// <summary>Upload / create tools: independent of the Reports menu, so a user who may import but not browse reports still gets them.</summary>
    private async Task AddImportToolsAsync(List<AiToolSpec> tools, CancellationToken cancellationToken)
    {
        var importKinds = await AllowedImportKindsAsync(cancellationToken);
        var fileKinds = importKinds.Where(k => k != AiImportKind.Plan).ToList();
        if (importKinds.Contains(AiImportKind.Plan))
        {
            tools.Add(new AiToolSpec("find_master_data",
                "List the active master entries a new material can use: brand, aop, design_type, season or movement_type (code - description). " +
                "Use it to help the user choose; never guess a code.",
                Schema(new
                {
                    kind = new { type = "string", @enum = new[] { "brand", "aop", "design_type", "season", "movement_type", "adjustment_reason", "movement_reason" } },
                    search = Str(),
                }, ["kind"])));

            var defs = await AllowedStepsAsync(cancellationToken);
            var fields = defs.SelectMany(d => d.Fields).GroupBy(f => f.Name).Select(g => g.First()).ToList();
            var props = new Dictionary<string, object> { ["type"] = new { type = "string", @enum = defs.Select(d => d.Type).ToArray() } };
            foreach (var f in fields) props[f.Name] = string.IsNullOrEmpty(f.Description) ? new { type = f.Type } : new { type = f.Type, description = f.Description };
            var catalogText = string.Join("\n", defs.Select(d =>
                $"- {d.Type}: {d.Description} Fields: " + string.Join(", ", d.Fields.Select(f => f.Name + (f.Required ? "*" : "")))));
            tools.Add(new AiToolSpec("preview_plan",
                "Check a set of changes the user asked for, WITHOUT saving anything. The steps run in dependency order and are saved as ONE unit after the user presses Confirm " +
                "(if any step fails nothing is saved). Never invent a value - ask the user. Fields marked * are required. Create a brand / AOP / design type only when it does not " +
                "already exist (check with find_master_data) and the user agreed. Step types:\n" + catalogText + "\nReturns what would happen, or the problem.",
                Schema(new
                {
                    steps = new { type = "array", items = new { type = "object", properties = props, required = new[] { "type" } } },
                }, ["steps"])));
        }

        if (fileKinds.Count > 0)
        {
            tools.Add(new AiToolSpec("preview_import",
                "Check an Excel file the user attached in the chat (it appears in their message as upload_id=...) WITHOUT saving anything. " +
                "Returns what the import would do and any problems. The user must then press Confirm on the card shown; you cannot save it. " +
                "Only use this when the user attached a file and asked for it to be imported/uploaded. If the file type is unclear, ask the user.",
                Schema(new
                {
                    upload_id = Str(),
                    kind = new
                    {
                        type = "string",
                        @enum = fileKinds.Select(ImportKindName).ToArray(),
                        description = "inward_pkm = inward unloading sheet with PKM; inward_no_pkm = inward without PKM; materials = material master; pullout = outward/loading sheet",
                    },
                    warehouse_id = new { type = "integer", description = "Needed for inward and pullout when the user has more than one warehouse." },
                }, ["upload_id", "kind"])));
        }

    }

    /// <summary>The plan steps this user may use: needs the AI Imports feature plus the portal permission behind each step.</summary>
    private async Task<IReadOnlyList<AiStepDef>> AllowedStepsAsync(CancellationToken ct)
    {
        if (_steps is not null) return _steps;
        var list = new List<AiStepDef>();
        if (await permissions.HasPermissionAsync(PermissionKeys.Ai.Imports, ct))
        {
            var off = await DisabledOperationsAsync(ct);
            foreach (var def in AiPlanSteps.All)
            {
                if (AiOperations.OfStep(def.Type) is { } op && off.Contains(op)) continue;
                foreach (var key in def.AnyOfPermissions)
                {
                    if (await permissions.HasPermissionAsync(key, ct)) { list.Add(def); break; }
                }
            }
        }

        return _steps = list;
    }

    /// <summary>Kinds of change the Platform Admin switched off for this organization (none when no database is wired in).</summary>
    private async Task<HashSet<string>> DisabledOperationsAsync(CancellationToken ct) => db is null ? [] : await AiOperations.DisabledAsync(db, ct);

    private static string ImportKindName(AiImportKind k) => k switch
    {
        AiImportKind.InwardPkm => "inward_pkm",
        AiImportKind.InwardNoPkm => "inward_no_pkm",
        AiImportKind.Materials => "materials",
        AiImportKind.Plan => "plan",
        _ => "pullout",
    };

    /// <summary>Uploads need the AI Imports feature AND the user's normal permission for that kind of upload on the portal.</summary>
    private async Task<IReadOnlyList<AiImportKind>> AllowedImportKindsAsync(CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync(PermissionKeys.Ai.Imports, ct)) return [];
        var kinds = new List<AiImportKind>();
        if (await permissions.HasPermissionAsync(PermissionKeys.Inward.Create, ct)) { kinds.Add(AiImportKind.InwardPkm); kinds.Add(AiImportKind.InwardNoPkm); }
        if (await permissions.HasPermissionAsync(PermissionKeys.Masters.Create, ct) || await permissions.HasPermissionAsync(PermissionKeys.Masters.Edit, ct)) kinds.Add(AiImportKind.Materials);
        if ((await AllowedStepsAsync(ct)).Count > 0) kinds.Add(AiImportKind.Plan);
        if (await permissions.HasPermissionAsync(PermissionKeys.Pullout.Create, ct)) kinds.Add(AiImportKind.Pullout);
        var off = await DisabledOperationsAsync(ct);
        return [.. kinds.Where(k => AiOperations.OfImport(k) is not { } op || !off.Contains(op))];
    }

    private async Task<string> FindMasterDataAsync(JsonElement a, CancellationToken ct)
    {
        if (!(await AllowedImportKindsAsync(ct)).Contains(AiImportKind.Plan)) return "Error: not available for this user.";
        var items = await imports.ListMastersAsync(S(a, "kind") ?? "", S(a, "search"), ct);
        return items.Count == 0 ? "No active entries found." : string.Join("\n", items);
    }

    private async Task<string> PreviewPlanAsync(JsonElement a, CancellationToken ct)
    {
        var allowed = await AllowedStepsAsync(ct);
        if (allowed.Count == 0) return "Error: this user cannot make changes from the chat. Tell them so.";
        if (string.IsNullOrEmpty(user.UserId)) return "Error: no signed-in user.";
        if (!a.TryGetProperty("steps", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() is 0 or > 10)
            return "Error: steps must list 1 to 10 steps.";

        var steps = new List<AiPlanStepDto>();
        var problems = new List<string>();
        var n = 0;
        foreach (var st in arr.EnumerateArray())
        {
            n++;
            var type = S(st, "type");
            // Checked here against THIS user's permissions, whatever the model asked for.
            var def = allowed.FirstOrDefault(d => d.Type == type);
            if (def is null) { problems.Add($"step {n}: '{type}' is not available for this user"); continue; }

            // Only the step's own fields are kept; blanks and zeros for required fields are refused, never defaulted.
            var missing = AiPlanSteps.Missing(def, st);
            if (missing.Count > 0) { problems.Add($"step {n} ({type}): still missing from the user: {string.Join(", ", missing)}"); continue; }
            steps.Add(new AiPlanStepDto(def.Type, st.Clone()));
        }

        if (problems.Count > 0) return "Error: " + string.Join("; ", problems) + ". Ask the user for these; do not guess.";

        var bytes = JsonSerializer.SerializeToUtf8Bytes(steps, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var preview = await imports.PreviewAsync(AiImportKind.Plan, bytes, null, ct);
        await actionLog.LogAsync(new AiActionRecord("preview", "plan: " + string.Join(", ", steps.Select(s => s.Type)), string.Join(" | ", preview.Lines), "ok"), ct);
        var uploadId = uploads.Put(user.UserId, "plan.json", bytes);
        var actionId = actions.Create(user.UserId, new AiPendingAction(AiImportKind.Plan, uploadId, null, preview.Title));

        _attachments.Add(new ChatAttachment("confirm", $"{preview.Title} ({steps.Count} step{(steps.Count == 1 ? "" : "s")})", ["Preview"],
            [.. preview.Lines.Select(l => (IReadOnlyList<string>)[l])], preview.Problems, ActionId: actionId, CanConfirm: true));
        return "NOTHING HAS BEEN SAVED. A confirmation card with Confirm and Cancel buttons is now shown. Read the card back to the user in plain words: list EVERY step, " +
               "state every Note (shared master data, stock changes), and repeat any value you chose for them. Then ask them to press Confirm. You cannot confirm for them.";
    }

    private async Task<string> PreviewImportAsync(JsonElement a, CancellationToken ct)
    {
        var allowed = await AllowedImportKindsAsync(ct);
        var kind = allowed.Where(k => k != AiImportKind.Plan).Cast<AiImportKind?>().FirstOrDefault(k => ImportKindName(k!.Value) == S(a, "kind"));
        if (kind is null) return "Error: that kind of upload is not available for this user. Tell them so.";
        if (string.IsNullOrEmpty(user.UserId)) return "Error: no signed-in user.";

        var uploadId = S(a, "upload_id");
        var upload = uploadId is null ? null : uploads.Get(user.UserId, uploadId);
        if (upload is null) return "Error: that file is not available (it may have expired). Ask the user to attach it again.";

        int? warehouseId = null;
        if (kind != AiImportKind.Materials)
        {
            var mine = await warehouses.GetAccessibleWarehousesAsync(ct);
            var asked = (int?)Positive(L(a, "warehouse_id"));
            if (asked is not null)
            {
                if (mine.All(w => w.Id != asked)) return "Error: the user has no access to that warehouse.";
                warehouseId = asked;
            }
            else if (mine.Count == 1) warehouseId = mine[0].Id;
            else return "Error: ask the user which warehouse this is for. Their warehouses: " + string.Join(", ", mine.Select(w => $"{w.Name} (id {w.Id})"));
        }

        var preview = await imports.PreviewAsync(kind.Value, upload.Bytes, warehouseId, ct);
        await actionLog.LogAsync(new AiActionRecord("preview", $"import: {kind.Value} ({upload.FileName})", string.Join(" | ", preview.Lines), "ok"), ct);
        var actionId = preview.CanConfirm
            ? actions.Create(user.UserId, new AiPendingAction(kind.Value, uploadId!, warehouseId, preview.Title))
            : null;

        _attachments.Add(new ChatAttachment("confirm", preview.Title + " - " + upload.FileName, ["Preview"],
            [.. preview.Lines.Select(l => (IReadOnlyList<string>)[l])], preview.Problems, ActionId: actionId, CanConfirm: preview.CanConfirm));

        return (preview.CanConfirm
                ? "NOTHING HAS BEEN SAVED. A confirmation card with Confirm and Cancel buttons is now shown to the user. "
                : "NOTHING HAS BEEN SAVED and nothing can be confirmed - the file has no usable rows. ")
            + $"Problems found: {preview.Problems}.\n" + string.Join("\n", preview.Lines)
            + "\nExplain this to the user in plain language (their language), say what the problems mean and how to fix the file if needed, "
            + "and ask them to press Confirm if they want to go ahead. You cannot confirm for them.";
    }

    public async Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken cancellationToken)
    {
        var result = await ExecuteCoreAsync(name, argumentsJson, cancellationToken);
        // Anything that makes a file, asks for a confirmation or failed must be redone fresh next time.
        if (name is "preview_plan" or "preview_import" or "export_file" || result.StartsWith("Error", StringComparison.Ordinal)) _notReusable = true;
        // Successful previews are logged where the preview is built (it knows what was previewed); a refused or failed one is logged here.
        if (name is "preview_plan" or "preview_import" && result.StartsWith("Error", StringComparison.Ordinal))
        {
            await actionLog.LogAsync(new AiActionRecord("preview", name, argumentsJson.Length > 1500 ? argumentsJson[..1500] : argumentsJson, "refused", result), cancellationToken);
        }

        return result;
    }

    private async Task<string> ExecuteCoreAsync(string name, string argumentsJson, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            var a = doc.RootElement;
            return name switch
            {
                "run_report" => await RunReportAsync(a, cancellationToken),
                "show_table" => ShowTable(a),
                "show_chart" => ShowChart(a),
                "aggregate" => await AggregateAsync(a, cancellationToken),
                "export_file" => await ExportAsync(a, cancellationToken),
                "preview_import" => await PreviewImportAsync(a, cancellationToken),
                "find_master_data" => await FindMasterDataAsync(a, cancellationToken),
                "preview_plan" => await PreviewPlanAsync(a, cancellationToken),
                _ => "Error: unknown tool.",
            };
        }
        catch (UnauthorizedAccessException)
        {
            return "Error: this user is not allowed to view that data.";
        }
        catch (GodrejWMS.Application.Common.Exceptions.ValidationException ex)
        {
            return "Error: " + string.Join("; ", ex.Errors.SelectMany(e => e.Value));
        }
        catch (ArgumentException ex)
        {
            return "Error: " + ex.Message;
        }
        catch (InvalidOperationException ex) when (name is "preview_plan" or "preview_import")
        {
            // The portal's own rule messages ("Rack A is already in an open cycle count", "Before scheduling: ... Confirm to schedule anyway.")
            // are written for users; the model needs them to explain, ask for agreement and retry.
            return "Error: " + ex.Message;
        }
        catch (JsonException)
        {
            return "Error: the tool arguments were not valid JSON.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "Error: that report could not be loaded (" + ex.GetType().Name + ").";
        }
    }

    private async Task<string> RunReportAsync(JsonElement a, CancellationToken ct)
    {
        var report = S(a, "report");
        var allowed = await AllowedAsync(ct);
        // Re-checked here no matter what the model asked for: a target outside the user's role never runs.
        var target = allowed.FirstOrDefault(t => t.Name.Equals(report, StringComparison.OrdinalIgnoreCase));
        if (target is null) return "Error: that report is not available for this user's role. Tell the user you can't help with it.";

        var filter = new ReportFilter(
            Search: S(a, "search"), Location: S(a, "location"), Zone: S(a, "zone"), Rack: S(a, "rack"),
            Sku: Positive(L(a, "sku")), Design: S(a, "design"), Pkm: (int?)Positive(L(a, "pkm")),
            From: D(a, "from_date"), To: D(a, "to_date")?.AddDays(1), Status: S(a, "status"), Reference: S(a, "reference"));

        var result = await AiReportRunner.RunAsync(mediator, target.Name, filter, ReportPageSize, ct);
        var id = "r" + (_results.Count + 1);
        _results[id] = result;

        // Shown back to the model so it can tell when a zero-row result came from a filter it chose itself.
        var applied = new Dictionary<string, object>();
        void Note(string k, object? v) { if (v is not null) applied[k] = v; }
        Note("search", filter.Search); Note("location", filter.Location); Note("zone", filter.Zone); Note("rack", filter.Rack);
        Note("sku", filter.Sku); Note("design", filter.Design); Note("pkm", filter.Pkm); Note("status", filter.Status);
        Note("reference", filter.Reference); Note("from_date", S(a, "from_date")); Note("to_date", S(a, "to_date"));

        var shown = result.Rows.Take(RowsToModel).ToList();
        return JsonSerializer.Serialize(new
        {
            result_id = id,
            report = result.Target,
            filters_applied = applied,
            note = result.TotalCount == 0 && applied.Count > 0
                ? "No rows with these filters. If the user did not ask for them, call run_report again WITHOUT them before saying there is no data."
                : result.Rows.Count < result.TotalCount
                    ? $"Only the first {result.Rows.Count} of {result.TotalCount} rows are available for tables, charts and exports. Tell the user the output is partial and suggest adding a filter."
                    : null,
            total_rows = result.TotalCount,
            rows_returned_to_you = shown.Count,
            stats = result.ExtraContext,
            // Added up here over every row: the model only sees the first ones and must never total them itself.
            totals_of_all_rows = Totals(result),
            columns = result.Columns,
            rows = shown,
        });
    }

    private static readonly System.Text.RegularExpressions.Regex Summable =
        new(@"^(quantity|boxes|total boxes|stock|requested|completed|pending|capacity|reserved|reservedcapacity|available|in|out|value|total value|locations|occupiedlocations)( \(?boxes\)?)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Sums of the quantity-like columns over the whole result; null when there is nothing to add up or the result was cut off.</summary>
    private static Dictionary<string, decimal>? Totals(AiReportResult result)
    {
        if (result.Rows.Count < 2 || result.Rows.Count < result.TotalCount) return null;
        var totals = new Dictionary<string, decimal>();
        foreach (var column in result.Columns.Where(c => Summable.IsMatch(c)))
        {
            decimal sum = 0;
            var any = false;
            foreach (var row in result.Rows)
            {
                if (!row.TryGetValue(column, out var text) || string.IsNullOrWhiteSpace(text)) continue;
                if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var n)) { any = false; break; }
                sum += n;
                any = true;
            }

            if (any) totals[column] = sum;
        }

        return totals.Count > 0 ? totals : null;
    }

    private string ShowTable(JsonElement a)
    {
        if (!TryResult(a, out var result, out var error)) return error;
        var title = S(a, "title") ?? result.Target;
        var maxRows = Math.Clamp((int?)L(a, "max_rows") ?? 25, 1, 100);
        var wanted = StrList(a, "columns");
        var columns = wanted.Count > 0 ? result.Columns.Where(c => wanted.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList() : [.. result.Columns];
        if (columns.Count == 0) columns = [.. result.Columns];

        _attachments.Add(new ChatAttachment("table", title, columns, ToRows(result, columns).Take(maxRows).ToList(), result.TotalCount));
        return $"Table shown to the user ({Math.Min(maxRows, result.Rows.Count)} of {result.TotalCount} rows).";
    }

    /// <summary>The custom-report builder: group / aggregate an already-fetched result in memory. It can only see rows the user's own report call returned.</summary>
    private static readonly System.Text.RegularExpressions.Regex PersonColumn =
        new(@"user|picker|\bby\b|operator|employee|staff|person|worker", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Counting or summing work per person IS productivity analysis, however it is built. When the Platform Admin has switched that feature
    /// off (or the user's role lacks it) the chat must not rebuild it from other reports such as Picking Details.</summary>
    private async Task<string> AggregateAsync(JsonElement a, CancellationToken ct)
    {
        if (StrList(a, "group_by").Any(g => PersonColumn.IsMatch(g)) && !await permissions.HasPermissionAsync(PermissionKeys.Reports.Productivity, ct))
        {
            return "Error: per-person productivity and rankings are not available for this user (the Productivity analysis is switched off for the organization or not allowed for their role). " +
                   "Tell the user so plainly; do not work it out another way.";
        }

        return Aggregate(a);
    }

    private string Aggregate(JsonElement a)
    {
        if (!TryResult(a, out var source, out var error)) return error;
        var groupNames = StrList(a, "group_by");
        if (groupNames.Count is < 1 or > 3) return "Error: group_by must name 1 to 3 columns.";
        var groups = new List<string>();
        foreach (var g in groupNames)
        {
            var col = ColumnOf(source, g);
            if (col is null) return $"Error: '{g}' is not a column of that result. Columns: " + string.Join(", ", source.Columns);
            groups.Add(col);
        }

        var measures = new List<(string Op, string? Column, string Label)>();
        if (a.TryGetProperty("measures", out var ms) && ms.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in ms.EnumerateArray())
            {
                var op = S(m, "op")?.ToLowerInvariant();
                if (op is not ("count" or "sum" or "avg" or "min" or "max")) return "Error: each measure needs op = count, sum, avg, min or max.";
                string? column = null;
                if (op != "count")
                {
                    column = ColumnOf(source, S(m, "column"));
                    if (column is null) return $"Error: measure '{op}' needs a column of that result. Columns: " + string.Join(", ", source.Columns);
                }

                measures.Add((op, column, op == "count" ? "count" : $"{op} of {column}"));
            }
        }

        if (measures.Count == 0) return "Error: give at least one measure.";

        var buckets = new Dictionary<string, (string[] Key, List<Dictionary<string, decimal>> Nums, int Count)>(StringComparer.OrdinalIgnoreCase);
        var skippedNonNumeric = 0;
        foreach (var row in source.Rows)
        {
            var key = groups.Select(g => row.TryGetValue(g, out var v) && !string.IsNullOrWhiteSpace(v) ? v : "(blank)").ToArray();
            var id = string.Join("\u001f", key);
            if (!buckets.TryGetValue(id, out var b)) buckets[id] = b = (key, [], 0);
            var nums = new Dictionary<string, decimal>();
            foreach (var m in measures.Where(m => m.Column is not null))
            {
                if (row.TryGetValue(m.Column!, out var raw) && TryNumber(raw, out var n)) nums[m.Column!] = n;
                else if (!string.IsNullOrWhiteSpace(row.GetValueOrDefault(m.Column!))) skippedNonNumeric++;
            }

            b.Nums.Add(nums);
            buckets[id] = b with { Count = b.Count + 1 };
        }

        decimal Calc((string Op, string? Column, string Label) m, (string[] Key, List<Dictionary<string, decimal>> Nums, int Count) b)
        {
            if (m.Op == "count") return b.Count;
            var vals = b.Nums.Where(x => x.ContainsKey(m.Column!)).Select(x => x[m.Column!]).ToList();
            if (vals.Count == 0) return 0;
            return m.Op switch { "sum" => vals.Sum(), "avg" => vals.Average(), "min" => vals.Min(), _ => vals.Max() };
        }

        var table = buckets.Values.Select(b => (b.Key, Vals: measures.Select(m => Calc(m, b)).ToArray())).ToList();
        var sortName = S(a, "sort_by");
        var desc = !(a.TryGetProperty("descending", out var d) && d.ValueKind == JsonValueKind.False);
        var sortMeasure = sortName is null ? 0 : measures.FindIndex(m => m.Label.Equals(sortName, StringComparison.OrdinalIgnoreCase));
        var sortGroup = sortName is null ? -1 : groups.FindIndex(g => g.Equals(sortName, StringComparison.OrdinalIgnoreCase));
        IEnumerable<(string[] Key, decimal[] Vals)> ordered = sortGroup >= 0
            ? (desc ? table.OrderByDescending(t => t.Key[sortGroup], StringComparer.OrdinalIgnoreCase) : table.OrderBy(t => t.Key[sortGroup], StringComparer.OrdinalIgnoreCase))
            : (desc ? table.OrderByDescending(t => t.Vals[Math.Max(0, sortMeasure)]) : table.OrderBy(t => t.Vals[Math.Max(0, sortMeasure)]));
        var limit = Math.Clamp((int?)L(a, "limit") ?? 50, 1, 500);
        var kept = ordered.Take(limit).ToList();

        var columns = groups.Concat(measures.Select(m => m.Label)).ToList();
        var rows = kept.Select(t => (IReadOnlyDictionary<string, string>)columns.Zip(t.Key.Concat(t.Vals.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture))))
            .ToDictionary(x => x.First, x => x.Second)).ToList();

        var id2 = "r" + (_results.Count + 1);
        var title = S(a, "title") ?? "Custom report";
        _results[id2] = new AiReportResult(title, columns, rows, buckets.Count, source.ExtraContext);

        var partial = source.Rows.Count < source.TotalCount
            ? $" Based on only the first {source.Rows.Count} of {source.TotalCount} rows of the source report - say so." : "";
        var skipped = skippedNonNumeric > 0 ? $" {skippedNonNumeric} non-numeric value(s) were ignored." : "";
        return JsonSerializer.Serialize(new
        {
            result_id = id2,
            report = title,
            note = $"Built from {source.Target} ({source.Rows.Count} rows), grouped by {string.Join(" / ", groups)}.{partial}{skipped}",
            total_groups = buckets.Count,
            rows_returned_to_you = Math.Min(kept.Count, RowsToModel),
            columns,
            rows = rows.Take(RowsToModel),
        });
    }

    private string ShowChart(JsonElement a)
    {
        if (!TryResult(a, out var result, out var error)) return error;
        var label = ColumnOf(result, S(a, "label_column"));
        if (label is null) return "Error: label_column is not a column of that result. Columns: " + string.Join(", ", result.Columns);
        var valueName = S(a, "value_column");
        var value = valueName is null ? null : ColumnOf(result, valueName);
        if (valueName is not null && value is null) return "Error: value_column is not a column of that result. Columns: " + string.Join(", ", result.Columns);

        var topN = Math.Clamp((int?)L(a, "top_n") ?? 10, 2, 20);
        var totals = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in result.Rows)
        {
            var key = row.TryGetValue(label, out var l) && !string.IsNullOrWhiteSpace(l) ? l : "(blank)";
            var add = 1m;
            if (value is not null)
            {
                if (!row.TryGetValue(value, out var v) || !TryNumber(v, out add)) continue;
            }

            totals[key] = totals.GetValueOrDefault(key) + add;
        }

        if (totals.Count == 0) return "Error: nothing numeric to chart in that column.";
        // Days read as a timeline: the latest ones, in date order. Everything else: the biggest first.
        var timeline = totals.Keys.All(k => DateOnly.TryParseExact(k, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
        var points = (timeline ? totals.OrderByDescending(p => p.Key, StringComparer.Ordinal).Take(topN).Reverse() : totals.OrderByDescending(p => p.Value).Take(topN))
            .Select(p => new ChatPoint(p.Key, p.Value)).ToList();
        var type = string.Equals(S(a, "chart"), "pie", StringComparison.OrdinalIgnoreCase) ? "pie" : "bar";
        // Slices are read as shares of everything, so the groups that are not drawn need a slice of their own.
        if (type == "pie" && totals.Count > points.Count && totals.Values.Sum() - points.Sum(p => p.Value) is > 0 and var rest)
            points.Add(new ChatPoint($"Others ({totals.Count - points.Count})", rest));
        _attachments.Add(new ChatAttachment(type, S(a, "title") ?? result.Target, Points: points));
        return $"Chart shown to the user with the {(timeline ? "latest" : "top")} {Math.Min(topN, totals.Count)} of {totals.Count} groups.";
    }

    private async Task<string> ExportAsync(JsonElement a, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync(PermissionKeys.Reports.Export, ct))
            return "Error: this user is not allowed to export. Tell them so.";
        if (!TryResult(a, out var result, out var error)) return error;
        if (string.IsNullOrEmpty(user.UserId)) return "Error: no signed-in user.";

        var csv = string.Equals(S(a, "format"), "csv", StringComparison.OrdinalIgnoreCase);
        var baseName = SafeFileName(S(a, "file_name") ?? result.Target);
        var rows = ToRows(result, result.Columns).ToList();
        byte[] bytes;
        string fileName, contentType;
        if (csv)
        {
            bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(ToCsv(result.Columns, rows))).ToArray();
            fileName = baseName + ".csv";
            contentType = "text/csv";
        }
        else
        {
            bytes = excel.WriteTable(baseName.Length > 31 ? baseName[..31] : baseName, result.Columns, rows);
            fileName = baseName + ".xlsx";
            contentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        }

        var id = downloads.Put(user.UserId, fileName, contentType, bytes);
        _attachments.Add(new ChatAttachment("download", fileName, DownloadId: id, FileName: fileName, TotalCount: rows.Count));
        var partial = rows.Count < result.TotalCount ? $" NOTE: the report has {result.TotalCount} rows but only the first {rows.Count} are in the file - tell the user." : "";
        return $"File '{fileName}' is ready for the user to download ({rows.Count} rows).{partial}";
    }

    // ---- helpers ----
    private bool TryResult(JsonElement a, out AiReportResult result, out string error)
    {
        var id = S(a, "result_id");
        if (id is not null && _results.TryGetValue(id, out var found)) { result = found; error = ""; return true; }
        result = null!;
        error = "Error: unknown result_id. Call run_report first and use the result_id it returns.";
        return false;
    }

    private static IEnumerable<IReadOnlyList<string>> ToRows(AiReportResult r, IReadOnlyList<string> columns) =>
        r.Rows.Select(row => (IReadOnlyList<string>)[.. columns.Select(c => row.GetValueOrDefault(c) ?? "")]);

    private static string? ColumnOf(AiReportResult r, string? name) =>
        name is null ? null : r.Columns.FirstOrDefault(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool TryNumber(string s, out decimal n) =>
        decimal.TryParse(s.Replace(",", "").Replace("%", "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out n);

    private static string ToCsv(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        static string Cell(string v)
        {
            // Leading = + - @ would make a spreadsheet run the cell as a formula; prefix them.
            if (v.Length > 0 && "=+-@".Contains(v[0]) && !decimal.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out _)) v = "'" + v;
            return v.Contains(',') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }

        var sb = new StringBuilder().AppendLine(string.Join(',', headers.Select(Cell)));
        foreach (var r in rows) sb.AppendLine(string.Join(',', r.Select(Cell)));
        return sb.ToString();
    }

    private static string SafeFileName(string name)
    {
        var cleaned = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ').ToArray()).Trim();
        return cleaned.Length == 0 ? "export" : cleaned.Length > 60 ? cleaned[..60] : cleaned;
    }

    private static object Str() => new { type = "string" };

    private static string Schema(object properties, string[] required) =>
        JsonSerializer.Serialize(new { type = "object", properties, required });

    private static string? S(JsonElement a, string key) =>
        a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;

    private static long? L(JsonElement a, string key) =>
        a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    /// <summary>Some models fill every optional number with 0 instead of leaving it out; 0 (or less) means "not given".</summary>
    private static decimal Dec(JsonElement a, string key) =>
        a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : 0m;

    private static long? Positive(long? v) => v is > 0 ? v : null;

    private static DateTimeOffset? D(JsonElement a, string key) =>
        S(a, key) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static List<string> StrList(JsonElement a, string key) =>
        a.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array
            ? [.. v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)]
            : [];
}
