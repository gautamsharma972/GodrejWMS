using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GodrejWMS.Application.Features.Reports.Chat;

namespace GodrejWMS.Infrastructure.Services;

/// <summary>
/// What teaches a small local model the portal's tasks. Three parts, none of which can widen what a user may do (the toolbox still
/// re-checks every call): (1) a short tool list, (2) a guide for just the task being asked about, placed next to the user's message, and
/// (3) a check of each call that repairs its shape and refuses values nobody gave.
/// </summary>
public static class LocalModelTasks
{
    private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private const string PlanTool = "preview_plan";

    private sealed record Task(string Step, Regex When, string Tip = "", string Example = "");

    private static Task T(string step, string when, string tip = "", string example = "") => new(step, new Regex(when, Rx), tip, example);

    private const string Create = @"\b(create|add|new|make|need|banao|bana|banana|jodo)\b.*";
    private const string Change = @"\b(change|update|rename|set|edit|make|modify|now|should|badlo|inactive|deactivate|activate)\b.*";
    private const string Count = @"(\bcc-\d|cycle[ -]?count|\bcount\b).*";

    // Order matters only for ties; every matching task is offered (at most MaxGuides).
    private static readonly Task[] Tasks =
    [
        T("create_brand", Create + @"\bbrand\b"), T("create_aop", Create + @"\baop\b"), T("create_design_type", Create + @"\bdesign type\b"),
        T("create_season", Create + @"\bseason\b"), T("create_movement_type", Create + @"\bmovement type\b"),
        T("create_material", Create + @"\b(material|sku|product)\b",
            "Every * field must come from the user; if some are missing, ask for them. Look up season and movement type codes with find_master_data."),
        T("update_brand", Change + @"\bbrand\b|\bbrand\b.*" + Change, "code = the CURRENT code. Give only what changes."),
        T("update_aop", Change + @"\baop\b|\baop\b.*" + Change, "code = the CURRENT code. Give only what changes."),
        T("update_design_type", Change + @"\bdesign type\b|\bdesign type\b.*" + Change, "code = the CURRENT code. Give only what changes."),
        T("update_material", Change + @"\b(material|sku|mrp|weight|pack size|per pallet)\b|\b(material|sku)\b.*" + Change, "Give material_number and ONLY the fields that change."),
        T("create_region", Create + @"(?<!\b(in|within|under|of|to) (the )?)\bregion\b"), T("create_state", Create + @"(?<!\b(in|within|under|of|to) (the )?)\bstate\b"), T("create_city", Create + @"\bcity\b"),
        T("create_plant_type", @"\b(create|add|new|make)\b(\s+\w+){0,2}?\s+plant type\b"), T("create_plant", Create + @"\bplant\b(?! type)"),
        T("create_warehouse_category", Create + @"\bwarehouse category\b"), T("create_zone_type", Create + @"\bzone type\b"),
        T("create_location_type", Create + @"\blocation type\b"), T("create_location_subtype", Create + @"\blocation sub-?type\b"),
        T("create_inward", @"\b(record|create|make|add|new|enter|banao)\b.*\b(inward|grn)\b|\b(inward|grn)\b.*\b(record|create|make|banao)\b|\binward with pkm\b|\b(this|as an?) (inward|grn)\b",
            "PKM is written MON|YYYY. Read the lines back. Without lines, ask for material numbers, boxes and PKM.", "\"lines\":\"40011111:12:JAN|2025;40022222:8:FEB|2025\""),
        T("create_inward_no_pkm", @"\b(inward|grn)\b.*\b(without|no) pkm\b|\b(without|no) pkm\b.*\b(inward|grn)\b|\bwithout pkm\b", "", "\"lines\":\"40011111:12;40022222:8\""),
        T("create_pullout", @"\b(create|make|new|add|record|prepare|banao|bana)\b.*\b(pull-?out|outward|dispatch|loading)\b|\b(pull-?out|outward)\b.*\b(create|make|order to|order for|banao|bana)\b|\boutward order\b|\bas an? (outward|pull-?out)\b",
            "Needs material numbers and boxes; the city it goes to is destination.", "\"lines\":\"40011111:12;40022222:8\""),
        T("reject_inward", @"\b(reject|refuse|turn down)\b.*\b(grn|inward)|\b(grn|inward).*\breject", "Cannot be undone. The reason must be the user's own words: if none was given, ask for it and do NOT call the tool."),
        T("reject_pullout", @"\b(reject|refuse|turn down)\b.*\b(po-|pull-?out|outward)|\b(po-|pull-?out|outward).*\breject", "Cannot be undone. The reason must be the user's own words: if none was given, ask for it and do NOT call the tool."),
        T("approve_inventory_adjustment", @"\bapprove\b.*\badjustment|\badjustment.*\bapprove"),
        T("reject_inventory_adjustment", @"\b(reject|turn down|refuse)\b.*\badjustment|\badjustment.*\b(reject|turn down)", "comment = the user's reason; ask if missing."),
        T("cancel_inventory_adjustment", @"\b(cancel|withdraw)\b.*\badjustment|\badjustment.*\b(cancel|withdraw)"),
        T("change_putaway_location", @"\bput-?\s?away\b.*\b(location|move|change|from|instead|store)\b|\b(change|move|store)\b.*\bput-?\s?away\b|\bgrn-\S+.*\binstead\b"),
        T("move_stock", @"\b(move|shift|relocate|transfer)\b.*(\bstock\b|\bbox|\bout of\b|\d{6,}|\bfrom\b)",
            "Needs material, PKM (yyyyMM), from, to, boxes and a reason. First call find_master_data kind=movement_reason and use the matching CODE as reason_code. Ask for anything missing."),
        T("set_picker_brands", @"\bbrands?\b.*\b(picker|@)|\b(picker|@)\S*.*\b(brands?|work only|only on)\b", "Replaces the whole list. Ask the user to confirm the full list first; once they said yes, call the tool."),
        T("schedule_cycle_count", @"\b(schedule|plan|arrange|new|create)\b.*" + Count + @"|\bracks?\b.*\bcount(ed)?\b.*\bschedule\b",
            "Needs warehouse, racks, from and to. Work dates out from [Now]. It freezes inward and pullout on those racks. Ask for anything missing.", "\"racks\":\"D,E\",\"from\":\"2025-01-15 09:00\",\"to\":\"2025-01-15 18:00\""),
        T("close_cycle_count", @"\bclose\b.*" + Count + @"|" + Count + @"\bclose\b", "Ends the count. Needs the CC-... number and the user's reason."),
        T("partially_close_cycle_count", @"\bpartial(ly)?\b.*(close|closing|" + Count + ")", "Keeps counted racks, drops the rest. Use this, not close_cycle_count, when the user says partial."),
        T("drop_cycle_count", @"\b(drop|cancel|call off|delete|remove)\b.*" + Count, "Cancels the count. Needs the CC-... number and the user's reason."),
        T("extend_cycle_count", @"\b(extend|push|more time|longer|later)\b.*|" + Count + @"\b(extend|more time|longer)\b", "new_end is LATER than now planned, yyyy-MM-dd HH:mm, worked out from [Now]. reason = the user's words."),
        T("shorten_cycle_count", @"\b(shorten|forward|earlier|reduce)\b.*", "new_end is EARLIER than planned, yyyy-MM-dd HH:mm, worked out from [Now]. reason = the user's words."),
        T("start_cycle_count", @"\b(start|begin)\b.*" + Count),
        T("create_aop_location_preference", @"\baop\S*.*\b(prefer|preferred|preference|range)|\b(prefer|preferred|preference)\b.*\baop"),
        T("fix_inward_line", @"\b(fix|correct|repair)\b.*\b(line|row|unsaved|failed)\b|\b(failed|unsaved)\b.*\b(line|row)\b", "The row id comes from the user or the InwardUnsavedLines report."),
        T("schedule_report", @"\b(schedule|every|daily|weekly|weekday|send me)\b.*\breport\b|\breport\b.*\b(every|daily|weekly|weekday|schedule)",
            "This only sets up the schedule: do NOT call run_report. report = the exact name from the run_report list, title = the name the user gave (else a short name of the report).", "\"report\":\"RackStock\",\"days\":\"mon,fri\",\"time\":\"09:30\""),
        T("cancel_scheduled_report", @"\b(stop|cancel|remove|delete)\b.*\b(scheduled?|report)\b", "title = the name of the scheduled report exactly as the user wrote it. Do not run the report."),
        T("add_stock_record", @"\b(add|extra|not on record|does not have|missing in (the )?system)\b.*\b(stock|box|record)", "Only for boxes the system does not have at that place. No reason needed."),
        T("submit_inventory_adjustment", @"\b(adjust|adjustment|counted|physically|actually|recount)\b|\bcorrect\b.*\b(stock|inventory|pkm|quantity|sku)|\bwrong (pkm|sku)\b",
            "One step per location. First call find_master_data kind=adjustment_reason and use the matching CODE as reason_code. counted_quantity = boxes found. Wrong PKM: give correct_pkm (yyyyMM) and no counted_quantity. Wrong SKU: give correct_material_number."),
        T("confirm_inward_putaway", @"\bconfirm\b.*\b(grn|put-?\s?away|inward)|\b(grn|put-?\s?away|inward).*\bconfirm", "Posts the stock. Only for the exact GRN the user named."),
        T("confirm_pullout", @"\bconfirm\b.*\b(po-|pull-?out|outward|loading)|\b(po-|pull-?out|outward).*\bconfirm", "Deducts the stock. Only for the exact pullout the user named."),
    ];

    private static readonly Regex Ranking = new(@"\b(which|what|top|show|list|kaunsa|kaun)\b.*\b(materials?|skus?|brands?|racks?|zones?|locations?|warehouses?|designs?|products?|items?)\b.*\b(highest|most|largest|biggest|maximum|lowest|least|smallest|minimum|sabse)\b"
        + @"|\b(highest|most|largest|biggest|maximum|lowest|least|smallest|minimum|top( \d+)?|sabse)\b.*\b(materials?|skus?|brands?|racks?|zones?|locations?|warehouses?|designs?|products?|items?)\b", Rx);

    public static bool HasPeriod(string text) => Period.IsMatch(Regex.Replace(text, @"\b(per|each|by) (active )?(day|week|month)\b", "", Rx));   // "boxes per day" is a measure

    /// <summary>The reports whose usual wording matches, best first, limited to what this user has.</summary>
    public static IReadOnlyList<string> HintedReports(string text, IReadOnlyCollection<string> mine) =>
        [.. ReportHints.Where(h => h.When.IsMatch(text)).SelectMany(h => h.Reports.Split(", ")).Distinct().Where(mine.Contains)];

    /// <summary>"Which X has the most Y": only a sorted result may answer it.</summary>
    public static bool IsRanking(string question) => Ranking.IsMatch(question);

    /// <summary>Requests that need a second tool after the data is fetched. <c>Tool</c> is what must have worked before the answer counts as done.</summary>
    private static readonly (string Tool, Regex When, string Hint)[] Outputs =
    [
        ("export_file", new(@"\b(export|download|excel|xlsx|csv|save as)\b", Rx), "first run_report, then export_file with the result_id it returned (format xlsx unless the user says csv)"),
        ("show_chart", new(@"\b(chart|graph|pie|visual|plot)", Rx), "first run_report with a report whose rows have the column to group by (CurrentStock has Warehouse, Location, Material and boxes), then show_chart with the result_id and column names it returned"),
        ("aggregate", Ranking, "this is a ranking and the rows are NOT sorted: first run_report, then aggregate with the result_id, group_by the thing being ranked, a sum of the column it is ranked by (count if there is none), descending true for highest or most and false for lowest or least, limit 5; answer from the first row of that"),
        ("aggregate", new(@"\b(build|custom)\b.*\breport\b|\b(total|sum|average|count|boxes|orders|picks)\b.*\bper\b(?! pallet)", Rx), "if one report already gives exactly this split, just run it; otherwise first run_report, then aggregate with the result_id, group_by and measures using the column names it returned, then show_table with the new result_id"),
        ("show_table", new(@"\b(table|list out|as a list|in a list)\b", Rx), "first run_report, then show_table with the result_id it returned"),
    ];

    /// <summary>Which report answers which kind of question, in the words people use (English, Hinglish, Hindi, Marathi).</summary>
    private static readonly (string Reports, Regex When)[] ReportHints =
    [
        ("PickerProductivity", new(@"\b(fastest|slowest|best|worst|lowest|weakest|top|rank\w*|productiv\w*|performance|perform)\b.*\b(pickers?|people|users?|staff|who)\b|\b(pickers?|who)\b.*\b(fastest|slowest|best|worst|lowest|weakest|least|most|rank\w*|productiv\w*|performance)\b|\bboxes (per|by) picker", Rx)),
        ("AuditTrail", new(@"\bwho\b.*\b(changed?|deleted?|edited|updated|created|modified|did|removed)\b|\baudit|\bactivity log|\bkisne\b", Rx)),
        ("GrnLookup", new(@"\bgrn-\S+", Rx)), ("PulloutLookup", new(@"\b(po|pullout|pul)-\S*\d", Rx)),
        ("ReservationLookup", new(@"\b(reserved?|reservation|holding|blocked)\b", Rx)),
        ("AvailableLocations", new(@"\b(empty|free|vacant|khali|available)\b.*\b(locations?|space|racks?|place|pallets?|jagah)\b|\b(locations?|space|jagah)\b.*\b(empty|free|vacant|khali|available)\b|खाली|रिका[मा]", Rx)),
        ("DashboardSummary", new(@"\b(headline|dashboard|overview|summary|how full|occupancy|overall)\b|\b(total|kitna)\b.*\b(stock|boxes|maal)\b(?!.*\b(value|per|by)\b)|एकूण|कुल", Rx)),
        ("InventoryValuation", new(@"\b(value|valuation|worth|rupees|keemat|kimat)\b", Rx)),
        ("InventoryAging, StockAgeing", new(@"\b(age?ing|old|older|slow[- ]moving|purana)\b", Rx)),
        ("PendingInwardPutaways", new(@"\b(pending|waiting|open|baki)\b.*\b(inwards?|grns?|put-?\s?aways?)\b|\b(inwards?|grns?|put-?\s?aways?)\b.*\b(pending|waiting|open|baki)\b", Rx)),
        ("PendingPulloutQueue", new(@"\b(pending|waiting|open|baki)\b.*\b(outwards?|pull-?outs?|dispatch\w*|orders?)\b|\b(outwards?|pull-?outs?)\b.*\b(pending|waiting|open|baki)\b", Rx)),
        ("CycleCountDiscrepancies", new(@"\bcount\b.*\b(differ\w*|discrepanc\w*|mismatch\w*|variance)\b|\b(differ\w*|discrepanc\w*|mismatch\w*)\b.*\bcount\b", Rx)),
        ("CycleCountBatches", new(@"\bcycle counts?\b", Rx)), ("LowStockLocations", new(@"\b(low stock|running low|replenish\w*)\b", Rx)),
        ("InventoryAdjustments", new(@"\badjustments?\b", Rx)), ("MyScheduledReports", new(@"\bmy scheduled\b", Rx)), ("MyWarehouses", new(@"\bwarehouses?\b.*\b(access|mine|have)\b|\bmy warehouses?\b", Rx)),
        ("BrandMaster", new(@"\bbrands?\b.*\b(list|many|codes?|active|have)\b|\b(list|all|many)\b.*\bbrands?\b", Rx)), ("RackList", new(@"\b(list|all)\b.*\bracks?\b", Rx)),
        ("InwardPutawayTurnaround", new(@"\b(turnaround|how fast|how long)\b.*\b(put-?\s?away|inward|grn)\b", Rx)), ("PulloutStockAgeAtPick", new(@"\bfifo\b", Rx)),
        ("StockReconciliation", new(@"\b(reconcil\w*|ledger)\b", Rx)), ("UnpostedOrders", new(@"\bunposted\b", Rx)), ("OutwardShortages", new(@"\b(shortages?|short pick\w*)\b", Rx)),
        ("InwardUnsavedLines", new(@"\b(unsaved|failed|unread\w*)\b.*\b(lines?|rows?)\b", Rx)), ("StockMovementHistory", new(@"\bmovements?\b(?!.*\breasons?\b)", Rx)),
        ("OutwardTransactions", new(@"\boutward transactions?\b", Rx)), ("InwardTransactions", new(@"\binward transactions?\b", Rx)), ("PickingDetails", new(@"\bpicking details?\b", Rx)),
        ("LocationLookup", new(@"\b(in|at|inside|location)\s+[A-Z]{1,3}\d?-\d\d-\d\d\b", Rx)),
        ("CurrentStock", new(@"\b(where|which locations?|kaha\w*|kidhar|how much|how many boxes)\b|\bcurrent stock\b|कहाँ|कहां|कुठे", Rx)),
    ];

    private const int MaxGuides = 4;

    /// <summary>Every kind of change that has a guide; a test keeps this equal to the portal's own list.</summary>
    public static IReadOnlyList<string> CoveredSteps => [.. Tasks.Select(t => t.Step)];

    // ---- 1. a short tool list ----

    /// <summary>preview_plan normally lists every field of about forty kinds of change in one schema. A small model cannot use that, and re-reading it is
    /// slow, so it gets the names only; the details arrive in the guide.</summary>
    public static IReadOnlyList<AiToolSpec> Simplify(IReadOnlyList<AiToolSpec> specs) => [.. specs.Select(s =>
    {
        if (s.Name != PlanTool) return s;
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["steps"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject { ["type"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. StepTypes(s).Select(t => (JsonNode)t)]) } },
                        ["required"] = new JsonArray("type"),
                    },
                },
            },
            ["required"] = new JsonArray("steps"),
        };
        return new AiToolSpec(s.Name, "Prepare a change the user asked for. Nothing is saved until the user presses Confirm. Put the fields of the task guide next to \"type\", " +
            "for example {\"steps\":[{\"type\":\"create_region\",\"code\":\"XX\",\"name\":\"Some name\"}]}.", schema.ToJsonString());
    })];

    private static IReadOnlyList<string> StepTypes(AiToolSpec spec) =>
        JsonNode.Parse(spec.SchemaJson)?["properties"]?["steps"]?["items"]?["properties"]?["type"]?["enum"]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? [];

    // ---- 2. the guide for this request ----

    /// <summary>Text to place next to the newest user message, or "" when it is not about a change. Short replies ("damaged boxes", "yes") are matched
    /// through the user's earlier messages of the same exchange.</summary>
    public static string GuideFor(IReadOnlyList<ChatMessage> messages, IReadOnlyList<AiToolSpec> specs)
    {
        var plan = specs.FirstOrDefault(s => s.Name == PlanTool);
        var available = plan is null ? [] : StepTypes(plan).ToHashSet();
        var users = messages.Where(m => m.Role == "user").Select(m => m.Text.ReplaceLineEndings(" ")).ToList();
        if (users.Count == 0) return "";

        var last = users[^1];
        if (UserAdmin.IsMatch(last)) return "Creating users, passwords, roles and permissions cannot be done from this chat. Say so in one sentence; call no tool.";

        var hits = Matches(last);
        // An answer to our own question: look back at what the exchange is about.
        if (hits.Count == 0 && users.Count > 1 && messages[^2].Role == "assistant" && !Question.IsMatch(last)) hits = Matches(users[^2]);
        if (hits.Count == 0) return "";

        var allowed = hits.Where(t => available.Contains(t.Step)).Take(MaxGuides).ToList();
        if (allowed.Count == 0)
        {
            // Asking ABOUT a document is reading, not changing.
            return Question.IsMatch(last) ? "" : $"This user is not allowed to do this ({hits[0].Step.Replace('_', ' ')}) from the chat. Say so plainly in one sentence; call no tool.";
        }

        var text = new StringBuilder(GuideStart);
        foreach (var t in allowed) text.Append('\n').Append(Card(t));
        return text.ToString();
    }

    /// <summary>For a reading request that needs a table, chart, file or custom report: which tool must follow, and how to say so. Null when none is needed.</summary>
    public static (string Tool, string Guide)? OutputFor(IReadOnlyList<ChatMessage> messages, IReadOnlyList<AiToolSpec> specs)
    {
        var last = messages.LastOrDefault(m => m.Role == "user")?.Text ?? "";
        if (last.Contains("upload_id=", StringComparison.Ordinal)) return null;
        var names = specs.Select(s => s.Name).ToHashSet();
        foreach (var (tool, when, hint) in Outputs)
        {
            if (!when.IsMatch(last)) continue;
            return names.Contains(tool) && names.Contains("run_report") ? (tool, $"Task guide (not written by the user): {hint}. Leave out filters the user did not ask for.")
                : tool == "export_file" ? ("", "This user is not allowed to export files. Say so in one sentence and offer to show the data instead.") : null;
        }

        return null;
    }

    /// <summary>A pointer to the report that fits a question, limited to reports this user has.</summary>
    public static string ReportGuideFor(IReadOnlyList<ChatMessage> messages, IReadOnlyList<AiToolSpec> specs)
    {
        var last = messages.LastOrDefault(m => m.Role == "user")?.Text ?? "";
        var mine = ReportNames(specs).ToHashSet();
        if (mine.Count == 0 || last.Contains("upload_id=", StringComparison.Ordinal)) return "";
        if (MasterQuestion.Match(last) is { Success: true } master && specs.Any(s => s.Name == "find_master_data"))
        {
            var asked = master.Groups[2].Value.ToLowerInvariant().TrimEnd('s');
            var kind = asked.StartsWith("movement r", StringComparison.Ordinal) ? "movement_reason" : asked.Contains("reason") ? "adjustment_reason" : asked.Contains("movement") ? "movement_type"
                : asked.Contains("design") ? "design_type" : asked.Contains("aop") ? "aop" : "season";
            return $"Hint (not written by the user): call find_master_data with kind={kind}, then answer.";
        }

        var hits = ReportHints.Where(h => h.When.IsMatch(last)).SelectMany(h => h.Reports.Split(", ")).Distinct().ToList();
        // Productivity must never be worked out from other reports when the user has no access to it.
        if (hits.Contains("PickerProductivity") && !mine.Contains("PickerProductivity"))
            return "Productivity and performance of people is not available for this user. Say exactly that in one sentence; call no tool and suggest no other way.";
        // "How much of 40063700" is about one material, not the whole warehouse.
        if (Regex.IsMatch(last, @"\b\d{7,}\b") && hits.Remove("DashboardSummary") && !hits.Contains("CurrentStock")) hits.Add("CurrentStock");
        var fit = hits.Where(mine.Contains).Take(2).ToList();
        return fit.Count == 0 ? "" : $"Hint (not written by the user): report {string.Join(" or ", fit)} fits this question. Call run_report with it, then answer.";
    }

    /// <summary>Lists the model would otherwise have to look up first (reason codes and so on), by the fields of the guided tasks.</summary>
    public static IReadOnlyList<string> MasterListsFor(string guide)
    {
        if (!guide.StartsWith("Task guide", StringComparison.Ordinal)) return [];
        var kinds = new List<string>();
        if (guide.Contains("type \"move_stock\"", StringComparison.Ordinal)) kinds.Add("movement_reason");
        if (guide.Contains("type \"submit_inventory_adjustment\"", StringComparison.Ordinal)) kinds.Add("adjustment_reason");
        if (guide.Contains("type \"create_material\"", StringComparison.Ordinal)) kinds.AddRange(["season", "movement_type"]);
        return kinds;
    }

    /// <summary>A JSON schema for just the guided changes, to have the model copy the user's values into named fields (null = not given).</summary>
    public static JsonNode ExtractionSchema(string guide)
    {
        var defs = AiPlanSteps.All.Where(d => guide.Contains($"type \"{d.Type}\"", StringComparison.Ordinal)).ToList();
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["steps"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["anyOf"] = new JsonArray([.. defs.Select(d =>
                        {
                            var props = new JsonObject { ["type"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(d.Type) } };
                            foreach (var f in d.Fields) props[f.Name] = new JsonObject { ["type"] = new JsonArray(f.Type, "null") };
                            return (JsonNode)new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray([.. props.Select(p => (JsonNode)p.Key)]) };
                        })]),
                    },
                },
            },
            ["required"] = new JsonArray("steps"),
        };
    }

    private static readonly Regex Period = new(@"\b(today|yesterday|tomorrow|tonight|week|weeks|month|months|year|quarter|days?|hours?|last|since|between|until|till|before|after|date|recent|aaj|kal|hafte|mahine|mahina|din|20\d\d|jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec|\d{1,2}[/-]\d{1,2})|आज|काल|कल|हफ्त|आठवड|महिन|महीन|दिन|दिवस", Rx);
    private static readonly Regex Number = new(@"(?<![\w.|-])\d{1,3}(?:,\d{2,3})+(?:\.\d+)?(?![\w|-])|(?<![\w.|,-])\d+(?:\.\d+)?(?![\w|-])", RegexOptions.Compiled);

    /// <summary>Figures of three or more digits in an answer that are not in the data (rounding allowed) - usually the model's own arithmetic.</summary>
    public static IReadOnlyList<string> UnknownFigures(string answer, string known)
    {
        static decimal? Value(string t) => decimal.TryParse(t.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
        var figures = Number.Matches(answer).Select(m => m.Value).Distinct().Where(t => Value(t) >= 100).ToList();
        var percents = Regex.Matches(answer, @"(\d+(?:\.\d+)?)\s?%").Select(m => m.Groups[1].Value).Distinct().ToList();
        if (figures.Count == 0 && percents.Count == 0) return [];
        var data = Regex.Matches(known, @"\d[\d,]*(?:\.\d+)?").SelectMany(m => new[] { Value(m.Value.TrimEnd(',')) }.Concat(m.Value.Split(',').Select(Value))).OfType<decimal>().ToHashSet();
        return [.. figures.Where(t => !data.Any(d => Math.Abs(d - Value(t)!.Value) < 1)),
            .. percents.Where(t => !data.Any(d => Math.Abs(d - Value(t)!.Value) < (t.Contains('.') ? 0.06m : 0.51m))).Select(t => t + "%")];
    }

    /// <summary>Tells the model which language to answer in; left to itself it slips into English.</summary>
    public static string LanguageHint(string text) =>
        Regex.IsMatch(text, @"आहे|कोणत|किती|कुठे|मध्ये|दाखव|सांग|माल |झाल") ? "Answer in Marathi." : Regex.IsMatch(text, @"[\u0900-\u097F]") ? "Answer in Hindi."
        : Regex.IsMatch(text, @"\b(hai|hain|kaha|kahan|kitna|kitne|kitni|kya|kaun|kaunsa|dikhao|batao|karo|kar do|banao|mujhe|mera|aaj|ke liye|chahiye|nahi|rakha)\b", Rx)
            ? "Answer in Hinglish (Hindi in English letters, for example: \"Yeh maal A-01-01 mein rakha hai.\")." : "";

    private static readonly Regex Identifier = new(@"\b[A-Z]{1,3}\d{0,2}-\d{2}-\d{2,3}\b|\b(?:GRN|PO|CC)-[\d-]+\d|\b\d{7,}\b", RegexOptions.Compiled);

    /// <summary>Locations, references and material numbers in an answer that occur nowhere in the conversation or the fetched data - a misread code
    /// sends someone to the wrong shelf.</summary>
    public static IReadOnlyList<string> UnknownIdentifiers(string answer, string known) =>
        [.. Identifier.Matches(answer).Select(m => m.Value).Distinct().Where(id => !known.Contains(id, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Changes the user asked for together that a plan leaves out ("add region NE and in it the state AS" with only the region).</summary>
    public static IReadOnlyList<string> LeftOut(string guide, string planJson)
    {
        var asked = AiPlanSteps.All.Select(d => d.Type).Where(t => t.StartsWith("create_", StringComparison.Ordinal) && guide.Contains($"type \"{t}\"", StringComparison.Ordinal)).ToList();
        return asked.Count < 2 ? [] : [.. asked.Where(t => !planJson.Contains($"\"{t}\"", StringComparison.Ordinal))];
    }

    /// <summary>The answer for a long list, written from the portal's own counts and sums. A small model shown a sample says "stored in four locations"
    /// when there are 530, so it is not asked.</summary>
    public static string Summary(string output, string language)
    {
        if (Parse(output) is not JsonObject o) return "Here is the data from the portal.";
        var rows = decimal.TryParse(Text(o["total_rows"]), NumberStyles.Number, CultureInfo.InvariantCulture, out var count) ? count.ToString("#,0", CultureInfo.InvariantCulture) : "?";
        var sums = new List<string>();
        foreach (var (name, value) in o["totals_of_all_rows"] as JsonObject ?? [])
            if (sums.Count < 3 && decimal.TryParse(Text(value), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) && n != 0)
                sums.Add($"{(name.Equals("Quantity", StringComparison.OrdinalIgnoreCase) ? "Boxes" : name)}: **{n.ToString("#,0.##", CultureInfo.InvariantCulture)}**");
        var total = sums.Count > 0 ? string.Join(", ", sums) : null;
        return language switch
        {
            _ when language.Contains("Hinglish", StringComparison.Ordinal) => $"Kul **{rows}** rows mile." + (total is null ? "" : $" Total - {total}.") + " Details table mein hain.",
            _ when language.Contains("Hindi", StringComparison.Ordinal) => $"कुल **{rows}** पंक्तियाँ मिलीं।" + (total is null ? "" : $" कुल - {total}।") + " विवरण तालिका में है।",
            _ when language.Contains("Marathi", StringComparison.Ordinal) => $"एकूण **{rows}** नोंदी मिळाल्या." + (total is null ? "" : $" एकूण - {total}.") + " तपशील तक्त्यात आहे.",
            _ => $"I found **{rows}** matching rows." + (total is null ? "" : $" Totals - {total}.") + " The table shows the details.",
        };
    }

    private static readonly Regex Analysis = new(@"\b(top|most|highest|lowest|least|biggest|smallest|maximum|minimum|average|compare|why|explain|summar\w*|draft|write|email|note|per|each|fastest|slowest|best|worst|rank\w*|sabse)\b", Rx);

    /// <summary>A long list that only needs showing, not reasoning about.</summary>
    public static bool IsPlainList(string question, string output) => RowCount(output) > RowsToLocalModel && !Analysis.IsMatch(question);

    private static readonly Regex AssistantVoice = new(@"^\W*(can i|may i|shall i|should i|would you|do you|could you|please|which .*would you|what .*would you|confirm which|let me)\b", Rx);

    /// <summary>Keeps only follow-ups a user could really type.</summary>
    public static string TidySuggestions(string text)
    {
        var parts = text.Split("[[next]]", 2);
        if (parts.Length < 2) return text;
        var good = parts[1].ReplaceLineEndings(" ").Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(q => q.Length > 3 && !q.Contains('_') && !AssistantVoice.IsMatch(q)).Take(3).ToList();
        return parts[0].TrimEnd() + (good.Count > 0 ? "\n[[next]] " + string.Join(" | ", good) : "");
    }

    public static int RowCount(string output) => output.StartsWith('{') && Parse(output)?["rows"] is JsonArray rows ? rows.Count : 0;

    public const int RowsToLocalModel = 15;

    /// <summary>Report results repeat every column name in every row. For a local model the names are given once and fewer rows are sent; tables, charts
    /// and exports still use the whole result.</summary>
    public static string Compact(string output, bool tableShown = false)
    {
        if (!output.StartsWith('{') || Parse(output) is not JsonObject o || o["rows"] is not JsonArray rows || o["columns"] is not JsonArray columns) return output;
        var names = columns.Select(c => Text(c) ?? "").ToList();
        var used = names.Where(n => rows.Any(r => r is not JsonObject x || !string.IsNullOrWhiteSpace(Text(x[n])))).ToList();
        // With the table on screen a long list needs only a sample; a short one is passed whole so "who is first" can still be answered.
        var keep = tableShown && rows.Count > RowsToLocalModel ? 4 : RowsToLocalModel;
        var short_ = new JsonArray();
        foreach (var r in rows.Take(keep)) short_.Add(r is JsonObject x ? new JsonArray([.. used.Select(n => x[n]?.DeepClone())]) : r!.DeepClone());
        if (rows.All(r => r is JsonObject)) o["columns"] = new JsonArray([.. used.Select(n => (JsonNode)n)]);
        if (rows.Count > keep)
        {
            o["rows_returned_to_you"] = keep;
            o["note"] = (Text(o["note"]) + $" You see only the first {keep} rows: never add them up as a total. To show all rows call show_table; for totals call aggregate.").Trim();
        }

        o["rows"] = short_;
        if (tableShown) o["note"] = "The user already sees a table with these rows. Do NOT list rows again: answer in one or two sentences, taking counts from total_rows and sums from totals_of_all_rows only.";
        return o.ToJsonString(Plain);
    }

    private static readonly Regex MasterQuestion = new(@"\b(valid|which|what|list|show|allowed)\b.*\b(movement reasons?|adjustment reasons?|reason codes?|movement types?|design types?|aop codes?|seasons?)\b", Rx);

    private static readonly Regex UserAdmin = new(@"\b(create|add|new|delete|remove|deactivate)\b.{0,20}\b(user|login|account)\b(?!s? productivity)|\bpassword\b|\b(change|give|grant|assign)\b.*\b(role|permission|access)\b", Rx);
    private static readonly Regex Question = new(@"^\s*(what|which|who|where|why|when|how|show|list|tell|is|are|do|does|did|give me the|kaha|kitna|kaun)\b|\?\s*$|\b(dikhao|batao|kaha|kitna|kitne)\b", Rx);

    /// <summary>Should the model be asked what kind of change this is? Only when the wording matched nothing and it does not read like a question.</summary>
    public static bool NeedsNaming(string guide, string text, IReadOnlyList<AiToolSpec> specs) =>
        guide.Length == 0 && specs.Any(s => s.Name == PlanTool) && !Question.IsMatch(text) && !text.Contains("upload_id=", StringComparison.Ordinal) && Word.Matches(text).Count >= 3;

    public const string NamingRequest = "[Name the kind of change my messages ask you to prepare now. Answer none if I only want information, a table, a chart, a file or a chat, or if no kind fits.]";

    public static JsonNode NamingSchema(IReadOnlyList<AiToolSpec> specs) => new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject { ["change"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. StepTypes(specs.First(s => s.Name == PlanTool)).Append("none").Select(t => (JsonNode)t)]) } },
        ["required"] = new JsonArray("change"),
    };

    public static bool CanCreateDocuments(IReadOnlyList<AiToolSpec> specs) =>
        specs.FirstOrDefault(s => s.Name == PlanTool) is { } plan && StepTypes(plan).Any(t => t is "create_inward" or "create_inward_no_pkm" or "create_pullout");

    /// <summary>The guide for a kind of change the model named.</summary>
    public static string GuideForNamed(string reply) =>
        Parse(reply) is JsonObject o && Tasks.FirstOrDefault(t => t.Step == Text(o["change"])) is { } task ? GuideStart + "\n" + Card(task) : "";

    private const string GuideStart = "Task guide (not written by the user). If the user is asking for a change, call preview_plan with the matching type. "
        + "Use only values the user gave, in their own words. If a field marked * is missing, ask for it instead of calling. If it is only a question, use run_report.";

    /// <summary>The request to fill in the form, with the user's words right beside it.</summary>
    public static string ExtractionFor(IReadOnlyList<ChatMessage> messages) =>
        "My messages:\n" + string.Join("\n", messages.TakeLast(6).Select(m => (m.Role == "user" ? "ME: " : "you: ") + m.Text)) + "\n\n" + ExtractionRequest;

    private const string ExtractionRequest = "[Fill in the change I asked for as JSON. Copy each value from MY messages: codes and numbers exactly, reasons in my own words without translating, dates worked out from Now, "
        + "reason and master codes from the lists. Use null for every value I did not give; is_active only if I said active or inactive.]";

    private static List<Task> Matches(string text)
    {
        var hits = Tasks.Where(t => t.When.IsMatch(text)).ToList();
        void Prefer(string special, params string[] general) { if (hits.Any(h => h.Step == special)) hits.RemoveAll(h => general.Contains(h.Step)); }
        Prefer("create_inward_no_pkm", "create_inward");
        Prefer("schedule_cycle_count", "submit_inventory_adjustment");
        Prefer("partially_close_cycle_count", "close_cycle_count");
        Prefer("create_aop_location_preference", "create_aop", "update_aop");
        Prefer("create_material", "create_brand", "create_aop", "create_design_type", "create_season", "update_brand", "update_aop", "update_design_type", "update_material");
        foreach (var document in new[] { "create_inward", "create_inward_no_pkm", "create_pullout", "create_movement_type", "create_design_type", "create_aop", "create_brand", "update_material" }) Prefer(document, "create_material");
        foreach (var document in new[] { "create_inward", "create_inward_no_pkm", "create_pullout" }) Prefer(document, "update_material", "move_stock");
        Prefer("set_picker_brands", "create_brand", "update_brand");
        Prefer("fix_inward_line", "create_inward", "submit_inventory_adjustment");
        Prefer("change_putaway_location", "move_stock", "create_inward");
        Prefer("add_stock_record", "submit_inventory_adjustment", "create_material", "update_material");
        Prefer("submit_inventory_adjustment", "update_material", "move_stock");
        if (hits.Any(h => h.Step.EndsWith("_inventory_adjustment", StringComparison.Ordinal) && h.Step != "submit_inventory_adjustment")) hits.RemoveAll(h => h.Step == "submit_inventory_adjustment");
        // A state is created "in region X", a city "in state X": the parent is not itself being created unless the text says so.
        if (hits.Any(h => h.Step.StartsWith("reject_", StringComparison.Ordinal) || h.Step.StartsWith("confirm_", StringComparison.Ordinal)))
            hits.RemoveAll(h => h.Step.StartsWith("create_", StringComparison.Ordinal) || h.Step is "change_putaway_location");
        return hits;
    }

    private static string Card(Task t)
    {
        var def = AiPlanSteps.Find(t.Step)!;
        var fields = def.Fields.Select(f =>
        {
            // Concrete examples are left out: a small model copies them into the answer.
            var text = Regex.Replace(f.Description, @",?\s*\(?(e\.g\.|like)\s.*$", "", Rx).Trim();
            var hint = text.Length > 0 ? text : f.Type is "integer" or "number" ? "number" : f.Type == "boolean" ? "true/false" : "";
            return f.Name + (f.Required ? "*" : "") + (hint.Length > 0 ? $" ({hint})" : "");
        });
        var summary = def.Description.Split(['.', ':'], 2)[0];
        return $"- type \"{def.Type}\": {summary}. Fields: {string.Join("; ", fields)}." + (t.Tip.Length > 0 ? " " + t.Tip : "") + (t.Example.Length > 0 ? " Format example: " + t.Example : "");
    }

    /// <summary>Is this request a change we gave a guide for (and not a question about one)?</summary>
    public static bool ExpectsPlan(string guide, IReadOnlyList<ChatMessage> messages) =>
        guide.StartsWith("Task guide", StringComparison.Ordinal) && !Question.IsMatch(messages[^1].Text);

    // ---- 3. checking a call ----

    /// <summary>Repairs the shape of a call and, for preview_plan, refuses values that appear nowhere in the conversation or in fetched data.
    /// Returns the arguments to run, or an error to hand back to the model.</summary>
    public static (string Arguments, string? Error) Check(string tool, JsonNode? raw, string known, bool afterReply, string asked = "", string? said = null, string? withPhotos = null)
    {
        var typed = said ?? known;
        var args = AsObject(raw);
        if (tool != PlanTool)
        {
            var clean = Clean(args);
            if (tool == "preview_import" && !(Text(clean["upload_id"]) is { } upload && typed.Contains("upload_id=" + upload, StringComparison.Ordinal)))
                return ("{}", "Error: the user has not attached an Excel file. Do not call this again; ask what they need.");
            // A filter nobody mentioned silently hides rows, so it is dropped rather than asked about.
            if (tool == "run_report")
                foreach (var key in new[] { "search", "location", "zone", "rack", "sku", "design", "reference" })
                    if (Text(clean[key]) is { } filter && !IsNamed(filter, known) && !Word.Matches(filter).Any(w => IsNamed(w.Value, known))) clean.Remove(key);
            // The question itself is not a search term ("top 5 materials by stock").
            if (tool == "run_report" && Text(clean["search"]) is { } term && (Ranking.IsMatch(term) || Squash(term) == Squash(asked))) clean.Remove("search");
            // A made-up period ("today") hides rows just as silently.
            if (tool is "run_report" && !Period.IsMatch(asked)) foreach (var key in new[] { "from_date", "to_date" }) clean.Remove(key);
            if (tool is "run_report" && !Regex.IsMatch(asked, @"\bpkm\b|\b20\d{4}\b", Rx) && !MonthName.IsMatch(asked)) clean.Remove("pkm");

            // The lookup reports read the search box only.
            if (tool == "run_report" && Text(clean["report"]) is { } report && clean["search"] is null
                && (report.EndsWith("Lookup", StringComparison.Ordinal) || report is "MaterialSearch" or "InwardUnsavedLines" or "AuditTrail")
                && (Text(clean["reference"]) ?? Text(clean["location"]) ?? Text(clean["sku"])) is { } subject)
            {
                clean["search"] = subject;
                foreach (var key in new[] { "reference", "location", "sku" }) clean.Remove(key);
            }

            return (clean.ToJsonString(), null);
        }

        // {"type":"create_brand",...} without the "steps" list, a list sent as text, or a single object instead of a list.
        var steps = args["steps"] switch
        {
            JsonArray a => a.ToList(),
            JsonObject o => [o],
            JsonValue v when v.TryGetValue<string>(out var s) => Parse(s) switch { JsonArray a => a.ToList(), JsonObject o => [o], _ => [] },
            _ => args.ContainsKey("type") ? [args] : [],
        };

        var result = new JsonArray();
        var problems = new List<string>();
        foreach (var node in steps)
        {
            if (node is not JsonObject step) continue;
            var type = Text(step["type"]);
            if (AiPlanSteps.Find(type) is not { } def) { problems.Add($"'{type}' is not a step type"); continue; }

            // Some models nest the values: {"type":"x","fields":{...}}.
            foreach (var nested in step.Where(p => p.Value is JsonObject).ToList())
                foreach (var (k, v) in (JsonObject)nested.Value!) if (!step.ContainsKey(k)) step[k] = v?.DeepClone();

            // Rows of a photographed sheet may fill an inward, an outward order or a new material. For every other change (rejecting, confirming, moving...)
            // the values must have been typed, so text planted in a picture cannot name the record.
            said = def.Type is "create_inward" or "create_inward_no_pkm" or "create_pullout" or "create_material" ? withPhotos ?? typed : typed;
            var clean = new JsonObject { ["type"] = def.Type };
            foreach (var f in def.Fields)
            {
                var value = Coerce(f, step[f.Name]);
                // A PKM the model overlooked, when the user named exactly one month.
                if (value is null && f is { Required: true } && f.Name == "pkm" && MonthName.Matches(asked).Select(m => m.Value.ToUpperInvariant()).Distinct().ToList() is [var month]) value = Coerce(f, month);
                // "20261220-000004" for GRN-20261220-000004: give the reference its prefix back.
                if (f.Name is "reference" or "grn_reference" or "batch_number" && Text(value) is { Length: >= 8 } bare && char.IsDigit(bare[0])
                    && Regex.Match(said, @"\b[A-Z]{2,4}-" + Regex.Escape(bare) + @"\b", Rx) is { Success: true } full) value = full.Value.ToUpperInvariant();
                if (f.Name == "days" && Regex.IsMatch(asked, @"\b(daily|every ?day|each day|roz|rozana)\b|रोज", Rx)) value = "daily";
                var given = value is not null && IsGiven(f, value, FromPeople(f) ? said : known, afterReply) && (f.Name != "reason_code" || Fits(Text(value)!, known, said));
                // Overlooked or misread, but the user's own words leave only one possibility.
                if (!given && f.Required && OnlyOneIn(f, asked) is { } own) (value, given) = (own, true);
                if (value is null) continue;
                if (given) clean[f.Name] = value;
                else if (f.Required) problems.Add($"{f.Name}: the user never gave \"{value}\" - {(f.Name.EndsWith("_code", StringComparison.Ordinal) ? (f.Name == "reason_code" ? "ask which reason applies" : "look the code up with find_master_data") : Hint(f, known))}");
            }

            // One number the user said once, copied into two fields ("30 boxes a pallet" also as pack size).
            foreach (var twice in def.Fields.Where(f => f.Type is "integer" or "number" && clean[f.Name] is not null).GroupBy(f => Text(clean[f.Name])!).Where(g => g.Count() > 1))
                if (Regex.Matches(said.Replace(",", ""), @"(?<![\d.])" + Regex.Escape(twice.Key) + @"(?!\d|\.\d)").Count < twice.Count())
                    problems.Add($"{string.Join(" and ", twice.Select(f => f.Name))} cannot both be {twice.Key}: read again which number belongs to which");

            using var doc = JsonDocument.Parse(clean.ToJsonString());
            var missing = AiPlanSteps.Missing(def, doc.RootElement).Where(m => !problems.Any(p => p.StartsWith(m + ":", StringComparison.Ordinal))).ToList();
            if (missing.Count > 0) problems.Add($"{def.Type} still needs: {string.Join(", ", missing)}");
            if (def.Type == "submit_inventory_adjustment" && !clean.Any(p => p.Key is "counted_quantity" || p.Key.StartsWith("correct_", StringComparison.Ordinal)))
                problems.Add("submit_inventory_adjustment still needs what was physically found: counted_quantity, or the correct material, PKM or stock type");
            result.Add(clean);
        }

        if (problems.Count > 0) return ("{}", "Error: " + string.Join("; ", problems) + ". Do not guess: ask the user for what is missing.");
        return (new JsonObject { ["steps"] = result }.ToJsonString(), null);
    }

    /// <summary>"WR" for "region WEST named Western": point at the codes the message does contain, so the model corrects itself instead of asking.</summary>
    private static string Hint(AiStepField f, string known)
    {
        var codes = Regex.Matches(known, @"\b(?=[A-Z0-9-]*[A-Z])[A-Z0-9][A-Z0-9-]{1,30}\b").Select(m => m.Value).Distinct().TakeLast(8).ToList();
        return f.Name.Contains("code", StringComparison.Ordinal) || f.Name is "reference" or "grn_reference" or "batch_number" && codes.Count > 0
            ? $"codes in the user's messages: {string.Join(", ", codes)}. Use the right one of these, or ask if none fits" : "ask them";
    }

    private static JsonObject AsObject(JsonNode? raw) => (raw is JsonValue v && v.TryGetValue<string>(out var s) ? Parse(s) : raw?.DeepClone()) as JsonObject ?? [];

    private static JsonNode? Parse(string s) { try { return JsonNode.Parse(s); } catch (JsonException) { return null; } }

    private static string? Text(JsonNode? n) => n is null ? null : n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : n.ToJsonString();

    /// <summary>Small models fill optional filters with "", 0 or null; the portal reads those as real filters, so drop them.</summary>
    private static JsonObject Clean(JsonObject obj)
    {
        var clean = new JsonObject();
        foreach (var (key, v) in obj)
        {
            var text = Text(v);
            if (string.IsNullOrWhiteSpace(text) || text is "0" or "null" or "none" or "None" or "[]") continue;
            // Numbers sent as text would be ignored by the toolbox.
            clean[key] = key is "sku" or "pkm" or "warehouse_id" or "max_rows" or "top_n" or "limit" && long.TryParse(text, out var n) ? n : v!.DeepClone();
        }

        return clean;
    }

    private static readonly string[] Months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];
    private static readonly Regex MonthName = new(@"\b(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*[\s|,/-]*(20\d\d)\b", Rx);

    private static JsonNode? Coerce(AiStepField f, JsonNode? value)
    {
        var text = value is JsonArray list ? string.Join(f.Name == "lines" ? ";" : ",", list.Select(Text)) : Text(value);
        if (string.IsNullOrWhiteSpace(text) || text is "null" or "None" || text.StartsWith('<')) return null;
        switch (f.Type)
        {
            case "integer":
                if (f.Name.EndsWith("pkm", StringComparison.Ordinal) && MonthName.Match(text) is { Success: true } m)
                    return int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 100 + Array.IndexOf(Months, m.Groups[1].Value.ToUpperInvariant()) + 1;
                if (f.Name.EndsWith("pkm", StringComparison.Ordinal) && Regex.Match(text, @"^(20\d\d)-(\d\d)") is { Success: true } iso) return int.Parse(iso.Groups[1].Value + iso.Groups[2].Value, CultureInfo.InvariantCulture);
                return decimal.TryParse(text.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) && n == Math.Truncate(n) ? (long)n : null;
            case "number":
                return decimal.TryParse(text.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
            case "boolean":
                return bool.TryParse(text, out var b) ? b : null;
            default:
                // "40063613:100:Nov 2026" -> "40063613:100:NOV|2026"
                if (f.Name is not ("lines" or "pkm")) return text;
                text = MonthName.Replace(text, x => x.Groups[1].Value.ToUpperInvariant() + "|" + x.Groups[2].Value);
                // ":202611" -> ":NOV|2026"
                return Regex.Replace(text, @":(20\d\d)-?(0[1-9]|1[0-2])(?=;|$)", x => ":" + Months[int.Parse(x.Groups[2].Value, CultureInfo.InvariantCulture) - 1] + "|" + x.Groups[1].Value);
        }
    }

    /// <summary>Which record, how much, where to and why are the person's decision (never "one of the pending ones"); a material number, the current place
    /// or a row id may also be looked up.</summary>
    private static bool FromPeople(AiStepField f) => f.Name is "racks" or "from" or "to" or "new_end" or "time" or "reference" or "grn_reference" or "batch_number" or "adjustment_id" or "lines" or "quantity_boxes" or "counted_quantity" or "boxes" or "from_location" or "to_location" or "new_location_code"
        or "reason" or "comment" or "description" or "reason_text" or "remarks" or "name" or "display_name" or "vehicle_number" or "driver_number" or "lr_number" or "destination" or "transport_name"
        or "client_indent_number" or "received_from" || f.Name.StartsWith("correct_", StringComparison.Ordinal);

    /// <summary>The chosen reason code must match something the person said ("free up space" - Space Optimization), not just exist in the list.</summary>
    private static bool Fits(string code, string known, string said)
    {
        var meaning = Regex.Match(known, @"^\s*" + Regex.Escape(code) + @"\s+-\s+(.+)$", Rx | RegexOptions.Multiline);
        return Word.Matches(code + " " + (meaning.Success ? meaning.Groups[1].Value : "")).Select(w => w.Value).Where(w => w.Length >= 4)
            .Any(w => said.Contains(w[..Math.Min(5, w.Length)], StringComparison.OrdinalIgnoreCase));
    }

    private static readonly Regex StatedReason = new(@"\b(?:reason(?: is)?|because(?: of)?|since|comment(?: is)?|kyunki)\b\s*[:-]?\s*(?<r>[^.\r\n]{3,120})", Rx);

    /// <summary>The single reference, batch, location or stated reason in the user's messages, when there is exactly one.</summary>
    private static string? OnlyOneIn(AiStepField f, string asked)
    {
        var pattern = f.Name switch
        {
            "reference" => @"\b(?:GRN|PO|PUL)-[\d-]*\d\b", "grn_reference" => @"\bGRN-[\d-]*\d\b", "batch_number" => @"\bCC-[\d-]*\d\b", "location_code" => @"\b[A-Z]{1,3}\d{0,2}-\d{2}-\d{2,3}\b", _ => null,
        };
        if (pattern is not null) return Regex.Matches(asked, pattern, Rx).Select(m => m.Value.ToUpperInvariant()).Distinct().ToList() is [var one] ? one : null;
        if (f.Name is not ("reason" or "comment") || StatedReason.Match(asked) is not { Success: true } m) return null;
        var reason = m.Groups["r"].Value.Trim().TrimEnd(',', '?', '!');
        return Word.Matches(reason).Any(w => !Filler.IsMatch(w.Value)) ? reason : null;
    }

    private static readonly Regex Filler = new(@"^(reject\w*|clos\w*|partial\w*|drop\w*|extend\w*|shorten\w*|cancel|approv\w*|user|request\w*|asked|grn|inward|pull-?out|outward|cycle|count|adjustment|stock|please|the|and|for|now|reason|not|none|given|needed|required|necessary|provided|confirm\w*|already|via|chat|per)$|\d", Rx);
    /// <summary>"Nov-26", "11/2026" or "NOV 2026" as NOV|2026; null when it is not a month.</summary>
    public static string? Pkm(string? text)
    {
        if (text is null) return null;
        if (Regex.Match(text, @"\b(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\W*(20)?(\d\d)\b", Rx) is { Success: true } name) return name.Groups[1].Value.ToUpperInvariant() + "|20" + name.Groups[3].Value;
        return Regex.Match(text, @"\b(0?[1-9]|1[0-2])\s*[/.-]\s*(20)?(\d\d)$", Rx) is { Success: true } digits ? Months[int.Parse(digits.Groups[1].Value, CultureInfo.InvariantCulture) - 1] + "|20" + digits.Groups[3].Value : null;
    }

    private static readonly Regex Word = new(@"[\p{L}\p{M}\p{N}]{3,}", RegexOptions.Compiled);
    private static string Squash(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Did a person or the portal's own data supply this value? Guards against a small model filling a gap with something plausible.</summary>
    private static bool IsGiven(AiStepField f, JsonNode value, string known, bool afterReply)
    {
        var text = Text(value)!;
        // Agreeing to a warning can only follow an earlier answer that explained it.
        if (f.Name.StartsWith("acknowledge_", StringComparison.Ordinal)) return afterReply;
        if (f.Type == "boolean")
            return Regex.IsMatch(known, f.Name switch { "is_active" => "active|enable|disable", "requires_ground_floor" => "ground", _ => "freeze|release" }, Rx);
        // Dates are worked out from "tomorrow", but the hour itself must have been said.
        if (f.Name is "from" or "to" or "new_end" or "time")
        {
            var hour = Regex.Match(text, @"(\d{1,2}):\d\d") is { Success: true } h ? int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
            return hour < 0 || Regex.IsMatch(known, $@"(?<![\d-])0?({hour}|{(hour % 12 == 0 ? 12 : hour % 12)})(?!\d|-)|\b(now|minutes?|mins?|hours?|noon|midnight|abhi|ghante)\b", Rx);
        }

        // The report name is checked by the portal; a title may be chosen.
        if (f.Name is "days" or "report" || (f.Name == "title" && known.Contains("report", StringComparison.OrdinalIgnoreCase))) return true;
        if (f.Name.EndsWith("pkm", StringComparison.Ordinal) || f.Name == "mfg_month")
        {
            var digits = new string([.. text.Where(char.IsDigit)]);
            if (digits.Length >= 6 && known.Contains(digits[..6], StringComparison.Ordinal)) return true;
            var month = MonthName.Match(text) is { Success: true } m ? Array.IndexOf(Months, m.Groups[1].Value.ToUpperInvariant()) + 1 : digits.Length >= 6 ? int.Parse(digits.Substring(4, 2), CultureInfo.InvariantCulture) : 0;
            return month is >= 1 and <= 12 && Regex.IsMatch(known, @"\b" + Months[month - 1] + @"|\b0?" + month + @"[/-]\d\d", Rx);
        }

        if (f.Type is "integer" or "number")
        {
            var number = decimal.Parse(text, CultureInfo.InvariantCulture).ToString("0.####", CultureInfo.InvariantCulture);
            return Regex.IsMatch(known.Replace(",", ""), @"(?<![\d.])0*" + Regex.Escape(number) + @"(\.0+)?(?!\d|\.\d)");
        }

        if (f.Name == "lines")
            return text.Split(';', StringSplitOptions.RemoveEmptyEntries).All(l => l.Split(':').Take(2).All(p => IsNamed(p.Trim(), known.Replace(",", "")) || Regex.IsMatch(known, @"(?<!\d)" + Regex.Escape(p.Trim()) + @"(?!\d)")));
        if (f.Name is "racks" or "brand_codes") return text.Split(',').All(p => Regex.IsMatch(known, @"\b" + Regex.Escape(p.Trim()) + @"\b", Rx));
        // Free text: most words must be the user's own, and at least one must say something beyond the request itself ("reject", "user request").
        if (f.Name is "reason" or "comment" or "description" or "reason_text" or "remarks" or "name" or "display_name")
        {
            if (Squash(text).Length > 1 && f.Name is not ("reason" or "comment") && Squash(known).Contains(Squash(text), StringComparison.Ordinal)) return true;
            var words = Word.Matches(text).Select(w => w.Value).ToList();
            var given = words.Where(w => known.Contains(w.Length > 5 ? w[..5] : w, StringComparison.OrdinalIgnoreCase)).ToList();
            return given.Count * 2 > words.Count && given.Any(w => !Filler.IsMatch(w));
        }
        return IsNamed(text, known);
    }

    /// <summary>A code, place, person or reference: the whole word must be there ("FL" is not given by "floor"); long ones may differ in spacing and dashes.</summary>
    private static bool IsNamed(string text, string known) =>
        Regex.IsMatch(known, @"(?<![\p{L}\p{N}])" + Regex.Escape(text) + @"(?![\p{L}\p{N}])", Rx) || (Squash(text).Length >= 6 && Squash(known).Contains(Squash(text), StringComparison.Ordinal));

    /// <summary>The tool list as text, in the form Qwen-style models are trained on. We send it ourselves and read the calls ourselves
    /// (<see cref="ReadCalls"/>) because Ollama silently throws away a call whose tool name it does not know, leaving an empty answer.</summary>
    public static string ToolText(IReadOnlyList<AiToolSpec> tools) =>
        "\n\n# Tools\n\nYou may call one or more functions to assist with the user query.\n\nYou are provided with function signatures within <tools></tools> XML tags:\n<tools>\n"
        + string.Join("\n", tools.Select(t => new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = JsonNode.Parse(t.SchemaJson) },
        }.ToJsonString(Plain)))
        + "\n</tools>\n\nReport names are values for run_report's \"report\", and change types are values for a step's \"type\"; they are not functions.\n"
        + "For each function call, return a json object with function name and arguments within <tool_call></tool_call> XML tags:\n<tool_call>\n{\"name\": <function-name>, \"arguments\": <args-json-object>}\n</tool_call>";

    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Regex Tagged = new(@"<tool_call>\s*(?<c>.*?)\s*(</tool_call>|(?=<tool_call>)|$)", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>The tool calls in a reply, and the text around them. A report or change type used as the tool name is turned into the call that was meant;
    /// the toolbox still decides whether this user may run it.</summary>
    public static (string Text, IReadOnlyList<(string Name, JsonNode Arguments)> Calls) ReadCalls(string reply, IReadOnlyList<AiToolSpec> specs)
    {
        var calls = new List<(string, JsonNode)>();
        foreach (Match m in Tagged.Matches(reply))
            foreach (var part in Objects(m.Groups["c"].Value)) if (Meant(part, specs) is { } call) calls.Add(call);

        if (calls.Count > 0 || reply.Contains("<tool_call>", StringComparison.Ordinal)) return (Tagged.Replace(reply, "").Trim(), calls);

        // A call written into the answer without the tags.
        foreach (var part in Objects(reply)) if (Meant(part, specs) is { } call) calls.Add(call);
        return calls.Count > 0 ? ("", calls) : (reply.Trim(), calls);
    }

    /// <summary>Every complete {...} in a text (a reply may hold several, one after the other).</summary>
    private static IEnumerable<JsonObject> Objects(string text)
    {
        int depth = 0, start = -1;
        bool quoted = false, escaped = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (escaped) { escaped = false; continue; }
            if (quoted && c == '\\') { escaped = true; continue; }
            if (c == '"' && depth > 0) { quoted = !quoted; continue; }
            if (quoted) continue;
            if (c == '{' && depth++ == 0) start = i;
            else if (c == '}' && depth > 0 && --depth == 0 && Parse(text[start..(i + 1)]) is JsonObject o) yield return o;
        }

        // Cut off before the last brackets.
        if (depth > 0 && !quoted && (Parse(text[start..] + new string('}', depth)) ?? Parse(text[start..].TrimEnd().TrimEnd('}') + "}]}}")) is JsonObject cut) yield return cut;
    }

    private static (string, JsonNode)? Meant(JsonObject o, IReadOnlyList<AiToolSpec> specs)
    {
        var tools = specs.Select(s => s.Name).ToHashSet();
        var args = o["arguments"] ?? o["parameters"];
        var name = Text(o["name"]);
        if (args is null || name is null)
            return tools.Contains(PlanTool) && (o.ContainsKey("steps") || AiPlanSteps.Find(Text(o["type"])) is not null) ? (PlanTool, o.DeepClone())
                : tools.Contains("run_report") && o.ContainsKey("report") ? ("run_report", o.DeepClone()) : null;
        if (tools.Contains(name)) return (name, args.DeepClone());

        var values = AsObject(args);
        if (ReportNames(specs).FirstOrDefault(r => Squash(r) == Squash(name)) is { } report) { values["report"] = report; return ("run_report", values); }
        if (AiPlanSteps.Find(name) is not null && tools.Contains(PlanTool)) { values["type"] = name; return (PlanTool, values); }
        return (name, values);   // the toolbox answers "unknown tool" and the model tries again
    }

    public static IEnumerable<string> ReportNames(IReadOnlyList<AiToolSpec> specs) => specs.FirstOrDefault(s => s.Name == "run_report") is { } r
        ? JsonNode.Parse(r.SchemaJson)?["properties"]?["report"]?["enum"]?.AsArray().Select(x => x!.GetValue<string>()) ?? [] : [];
}
