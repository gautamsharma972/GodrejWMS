using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GodrejWMS.Application.Features.Reports.Chat;

namespace GodrejWMS.Infrastructure.Services;

/// <summary>What the user wants to see. <see cref="Report"/> is null when the wording does not settle which report it is (the model then picks it).</summary>
public sealed record ReportRequest(string? Report, JsonObject Args, bool Bar, bool Pie, bool Table, bool Export, bool Person, bool Ranking = false)
{
    public bool Charts => Bar || Pie;
}

/// <summary>
/// Charts, performance profiles and "report by X" for the local chat, done in code. Left to a small model, the charts and the words next to them
/// came from different numbers, and "now as a pie chart" forgot what it was about. Here the portal's tools fetch and draw, and the text is written
/// from the very points that were drawn. Every call still goes through the toolbox, so permissions and warehouse access are unchanged.
/// </summary>
public static class LocalReports
{
    private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    /// <summary>How a report is drawn unless the user names other columns. A null value counts rows.</summary>
    private sealed record Shape(string Label, string? Value, string Title);

    private static readonly Dictionary<string, Shape> Shapes = new()
    {
        ["PickerProductivity"] = new("Full Name", "Boxes", "Picker performance"), ["OutwardCompletionByUser"] = new("Full Name", "Boxes", "Outward completed by user"),
        ["InwardCompletionByUser"] = new("Full Name", "Boxes", "Inward completed by user"), ["MovementActivityByUser"] = new("User Name", "Total Quantity Boxes", "Stock movements by user"),
        ["CurrentStock"] = new("Description", "Quantity", "Current stock"), ["SkuStock"] = new("Description", "Quantity", "Current stock by material"),
        ["LocationStock"] = new("Location", "Quantity", "Current stock by location"), ["RackStock"] = new("Rack", "Quantity", "Current stock by rack"),
        ["ZoneStock"] = new("Zone", "Quantity", "Current stock by zone"), ["PkmStock"] = new("PKM", "Quantity", "Current stock by PKM"),
        ["StockAgeing"] = new("Age Bucket", "Boxes", "Stock ageing"), ["InventoryAging"] = new("Age Bucket", "Total Boxes", "Stock ageing"),
        ["InventoryValuation"] = new("Material Description", "Total Value", "Stock value by material"), ["WarehouseUtilizationByZone"] = new("Zone Name", "Occupied Boxes", "Warehouse use by zone"),
        ["MaterialStockReport"] = new("Material Description", "Box Quantity", "Stock by material"), ["LocationStockReport"] = new("Location Code", "Stock Qty", "Stock by location"),
        ["LowStockLocations"] = new("Location Code", "Quantity Boxes", "Low stock locations"), ["RackList"] = new("Code", "Occupancy Percent", "Rack occupancy"),
        ["InwardTransactions"] = new("Day", "Requested", "Inward by day"), ["InwardDetails"] = new("Day", "Requested", "Inward by day"), ["InwardExceptions"] = new("Status", null, "Inward exceptions"),
        ["OutwardTransactions"] = new("Day", "Requested", "Outward by day"), ["PendingPicking"] = new("Description", "Pending", "Pending picking"), ["OutwardShortages"] = new("Description", "Requested", "Outward shortages"),
        ["PickingDetails"] = new("Day", "Quantity", "Boxes picked by day"), ["MovementReasonsBreakdown"] = new("Reason Name", "Total Quantity Boxes", "Stock movements by reason"),
        ["MovementLocationChurn"] = new("Location Code", "Total Moves", "Most active locations"), ["PulloutLocationUtilization"] = new("Zone Name", "Total Quantity Boxes", "Picks by zone"),
        ["InwardRejectionReasons"] = new("Reason", "Grn Count", "Rejected GRNs by reason"), ["PendingInwardPutaways"] = new("Reference Number", "Total Quantity Boxes", "Pending put-aways"),
        ["PendingPulloutQueue"] = new("Reference Number", "Total Quantity Boxes", "Pending outward orders"), ["PendingConfirmationReport"] = new("Kind", null, "Waiting for confirmation"),
        ["CycleCountBatches"] = new("Batch Number", "Completion Percent", "Cycle count progress"), ["CycleCountDiscrepancies"] = new("Rack Code", null, "Cycle count differences by rack"),
        ["StockReconciliation"] = new("Check", null, "Stock reconciliation"), ["ConsolidatedPicklist"] = new("Aop Code", "Total Boxes", "Consolidated pick-list"),
        ["InventoryAdjustments"] = new("Status", null, "Stock adjustments by status"),
    };

    private static readonly string[] People = ["PickerProductivity", "OutwardCompletionByUser", "InwardCompletionByUser"];

    /// <summary>Words that name a column to group by, and the column names that go with them (the first one the report has is used).</summary>
    private static readonly (Regex Word, string[] Columns)[] Groups =
    [
        (new(@"\b(materials?|skus?|items?|products?)\b", Rx), ["Description", "Material Description"]), (new(@"\b(locations?|positions?)\b", Rx), ["Location", "Location Code"]),
        (new(@"\bracks?\b", Rx), ["Rack", "Rack Code"]), (new(@"\bzones?\b", Rx), ["Zone", "Zone Name"]), (new(@"\bwarehouses?\b", Rx), ["Warehouse", "Warehouse Name", "Warehouse Code"]),
        (new(@"\bbrands?\b", Rx), ["Brand Code"]), (new(@"\baop\b", Rx), ["Aop Code"]), (new(@"\b(pkm|months?|mfg)\b", Rx), ["PKM", "Mfg Month Label", "Pkm"]), (new(@"\bdesigns?\b", Rx), ["Design", "Design Type"]),
        (new(@"\bstatus\b", Rx), ["Status"]), (new(@"\b(age|ageing|aging)\b", Rx), ["Age Bucket"]), (new(@"\bseasons?\b", Rx), ["Season Name"]), (new(@"\b(day|date|daily)\b", Rx), ["Day"]),
        (new(@"\breasons?\b", Rx), ["Reason", "Reason Name", "Reason Code"]), (new(@"\bdestinations?\b", Rx), ["Destination"]),
    ];

    private static readonly (Regex Word, string[] Columns)[] Measures =
    [
        (new(@"\bskip(ped|s)?\b", Rx), ["Skipped Picks"]), (new(@"\bshort picks?\b", Rx), ["Short Picks"]), (new(@"\b(per|each) (active )?day\b|\bspeed\b", Rx), ["Boxes Per Active Day"]),
        (new(@"\borders?\b", Rx), ["Orders"]), (new(@"\bitems?\b", Rx), ["Items"]), (new(@"\b(value|worth|rupees)\b", Rx), ["Total Value"]), (new(@"\brejections?\b", Rx), ["Rejections"]),
        (new(@"\bwithin target\b", Rx), ["Within Target Percent"]), (new(@"\bboxes\b", Rx), ["Boxes", "Quantity", "Total Boxes", "Total Requested Boxes", "Total Quantity Boxes"]),
    ];

    private static readonly Regex Bar = new(@"\b(bar|column)s?\b", Rx);
    private static readonly Regex Pie = new(@"\b(pie|donut|doughnut)\b", Rx);
    private static readonly Regex Chart = new(@"\b(charts?|graphs?|graphical\w*|visual\w*|plot|diagram)\b", Rx);
    private static readonly Regex Table = new(@"\b(table|tabular)\b", Rx);
    private static readonly Regex Export = new(@"\b(export|download|excel|xlsx|csv)\b", Rx);
    private static readonly Regex Report = new(@"\b(report|breakdown|summary|analysis)\b", Rx);
    private static readonly Regex Performance = new(@"\b(performance|productivity)\b", Rx);
    private static readonly Regex BestOrWorst = new(@"\b(fastest|slowest|best|worst|top|most|least|lowest|highest|weakest|rank\w*)\b", Rx);
    private static readonly Regex Worst = new(@"\b(slowest|worst|least|lowest|weakest)\b", Rx);
    private static readonly Regex PersonName = new(@"\b(?:picker|supervisor|user)\s?-?\s?\d{1,3}\b|\b[\w.]+@[\w.]+\b", Rx);
    private static readonly Regex PointsBack = new(@"\b(this|that|it|these|those|same|above|also|instead|now|again|as well|isko|iska|ise|yeh|ye|wahi)\b", Rx);
    private static readonly Regex StockBy = new(@"\b(stock|inventory)\b.*\b(?:by|per|for each|across|of (?:all|each))\s+(?:the\s+)?(?<g>\w+)|\b(?<g>material|sku|location|rack|zone|brand|warehouse|pkm|month|design|aop|age)[- ]?wise\b.*\b(stock|inventory)\b|\b(stock|inventory)\b.*\b(?<g>material|sku|location|rack|zone|brand|warehouse|pkm|month|design|aop|age)[- ]?wise\b", Rx);
    private static readonly Regex Schedules = new(@"\b(schedule|every (day|week|month|mon|tue|wed|thu|fri|sat|sun)\w*|daily at|each day at)\b", Rx);

    /// <summary>Reads the request. Null when it is not about charts, a performance profile or a "report by X".
    /// <paramref name="earlier"/> is the last report of this conversation, used when the message itself names no subject ("now as a pie chart").</summary>
    public static ReportRequest? Understand(string text, JsonObject? earlier, IReadOnlyList<string> hinted, IReadOnlyCollection<string> mine)
    {
        if (Schedules.IsMatch(text) || LocalModelTasks.IsRanking(text) || text.Contains("upload_id=", StringComparison.Ordinal)) return null;
        bool pie = Pie.IsMatch(text), chart = Chart.IsMatch(text), bar = Bar.IsMatch(text) || (chart && !pie), table = Table.IsMatch(text), export = Export.IsMatch(text);
        var performance = Performance.IsMatch(text);
        var person = PersonName.Match(text);
        bar = bar && (chart || pie || PointsBack.IsMatch(text) || Regex.IsMatch(text, @"\bbars?\b", Rx));

        ReportRequest Make(string? report, JsonObject args, bool isPerson = false) =>
            new(report, args, bar, pie, table || (Report.IsMatch(text) && !isPerson && !export), export, isPerson);

        // Stock split by something: settled by the wording alone.
        if (StockBy.Match(text) is { Success: true } by && ReportFor(by.Groups["g"].Value) is { } stock && mine.Contains(stock) && !Specific(text))
            return bar || pie || table || export || Report.IsMatch(text) ? Make(stock, new JsonObject { ["report"] = stock }) : null;

        var people = hinted.Contains("PickerProductivity") || (performance && person.Success) || ((bar || pie) && Regex.IsMatch(text, @"\bpickers?\b", Rx) && !Regex.IsMatch(text, @"\b(brand|location|pending)s?\b", Rx));
        // "Rank by boxes picked" names its measure: that is a chart of exactly that.
        if (people && !person.Success && BestOrWorst.IsMatch(text) && !Worst.IsMatch(text) && !pie && Regex.IsMatch(text, @"\b(by|most) (boxes|orders|items)\b(?! per)", Rx)) (bar, performance) = (true, true);
        else if (people && !person.Success && !bar && !pie && BestOrWorst.IsMatch(text) && mine.Contains("PickerProductivity"))
            return LocalModelTasks.HasPeriod(text) ? Make(null, []) with { Ranking = true } : Make("PickerProductivity", new JsonObject { ["report"] = "PickerProductivity" }) with { Ranking = true };
        if (people && mine.Contains("PickerProductivity") && (performance || bar || pie || table || export))
        {
            if (LocalModelTasks.HasPeriod(text)) return Make(null, [], person.Success);
            var args = new JsonObject { ["report"] = "PickerProductivity" };
            if (person.Success) args["search"] = person.Value.Trim();
            return Make("PickerProductivity", args, person.Success);
        }

        if (!(bar || pie || table || export) && !(person.Success && PointsBack.IsMatch(text))) return null;

        // Nothing named: it is about what was just shown.
        var named = hinted.Count > 0 || StockBy.IsMatch(text) || Specific(text);
        if (!named && earlier is not null && earlier["report"]?.ToString() is { } last && mine.Contains(last) && !LocalModelTasks.HasPeriod(text))
        {
            var args = (JsonObject)earlier.DeepClone();
            var one = person.Success && People.Contains(last);
            if (one) args["search"] = person.Value.Trim();
            else if (People.Contains(last) && Regex.IsMatch(text, @"\b(all|every|sab|everyone)\b", Rx)) args.Remove("search");
            return Make(last, args, one);
        }

        if (hinted.Count == 1 && mine.Contains(hinted[0]) && Shapes.ContainsKey(hinted[0]) && !Specific(text) && !LocalModelTasks.HasPeriod(text))
            return Make(hinted[0], new JsonObject { ["report"] = hinted[0] });
        return bar || pie ? Make(null, []) : null;
    }

    /// <summary>A chart or table request that names nothing, with nothing before it.</summary>
    public static bool NeedsSubject(string text, JsonObject? earlier, IReadOnlyList<string> hinted) =>
        earlier is null && hinted.Count == 0 && (Bar.IsMatch(text) && Chart.IsMatch(text) || Pie.IsMatch(text) || Chart.IsMatch(text)) && !StockBy.IsMatch(text) && !Specific(text)
        && !Regex.IsMatch(text, @"\b(stock|inventory|material|location|rack|zone|brand|order|picker|inward|outward|grn|pull-?out|warehouse|count|movement|reject\w*|user|value|aop|pkm)s?\b", Rx);

    public static string? PersonIn(string text) => PersonName.Match(text) is { Success: true } m ? m.Value.Trim() : null;

    private static bool Specific(string text) => Regex.IsMatch(text, @"\b\d{6,}\b|\b[A-Z]{1,3}\d{0,2}-\d{2}-\d{2,3}\b|\b(GRN|PO|PICK|CC|ADJ)-\d", Rx);

    private static string? ReportFor(string group) => group.ToLowerInvariant().TrimEnd('s') switch
    {
        "material" or "sku" or "item" or "product" => "SkuStock", "location" or "position" => "LocationStock", "rack" => "RackStock", "zone" => "ZoneStock", "pkm" or "month" or "mfg" => "PkmStock",
        "brand" or "aop" or "age" => "StockAgeing", "warehouse" or "design" => "CurrentStock", _ => null,
    };

    /// <summary>The columns to draw: what the user named if the report has it, else the usual ones. Null when the report has neither.</summary>
    public static (string Label, string? Value, string Title)? Columns(string report, IReadOnlyList<string> columns, string text)
    {
        if (!Shapes.TryGetValue(report, out var shape)) return null;
        string? Named((Regex Word, string[] Columns)[] words) => words.Where(w => w.Word.IsMatch(text)).Select(w => w.Columns.FirstOrDefault(c => columns.Contains(c))).FirstOrDefault(c => c is not null);
        var people = People.Contains(report);
        var label = (people ? null : Named(Groups)) ?? shape.Label;
        var value = Named(Measures) ?? shape.Value;
        if (!columns.Contains(label) || (value is not null && !columns.Contains(value))) return null;
        var title = label == shape.Label && value == shape.Value ? shape.Title : $"{(value is null ? "Count" : Name(value))} by {Name(label).ToLowerInvariant()}";
        return (label, value, people && value != shape.Value ? $"{shape.Title} - {Name(value!).ToLowerInvariant()}" : title);
    }

    private static string Name(string column) => column switch { "Quantity" or "Total Quantity Boxes" or "Box Quantity" or "Stock Qty" => "Boxes", "Description" or "Material Description" => "Material", "Full Name" => "Person", "Grn Count" => "GRNs", _ => column };

    /// <summary>Averages and percentages do not add up to a whole, so a pie of them would mislead.</summary>
    public static bool AddsUp(string? value) => value is null || !Regex.IsMatch(value, @"percent|per |average", Rx);

    // ---- the words ----

    private static string N(decimal n) => n.ToString("#,0.##", CultureInfo.InvariantCulture);

    /// <summary>The text beside a chart, written from the points that were drawn.</summary>
    public static string ChartText(string title, string? value, IReadOnlyList<ChatPoint> points, int groups, decimal? total, bool pieSkipped, string? period, string? person)
    {
        var real = points.Where(p => !IsRest(p)).ToList();
        var sum = AddsUp(value) ? total ?? (groups <= real.Count ? real.Sum(p => p.Value) : null) : null;
        var unit = value switch { null or "Total Value" => "", "Grn Count" => " GRNs", _ => " " + Name(value).ToLowerInvariant() };
        string Amount(decimal n) => (value == "Total Value" ? "₹" : "") + N(n);
        var timeline = real.Count > 1 && real.All(p => DateOnly.TryParseExact(p.Label, "yyyy-MM-dd", out _));
        string Label(string l) => timeline && DateOnly.TryParseExact(l, "yyyy-MM-dd", out var d) ? d.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : Tidy(l);
        var text = new StringBuilder($"**{title}**").Append(period is null ? "" : $" ({period})").Append(groups > real.Count ? $" - the {(timeline ? "latest" : "top")} {real.Count} of {N(groups)}{(timeline ? " days" : "")}." : ".");
        if (sum is > 0) text.Append($" Total: **{Amount(sum.Value)}**{unit}.");
        text.Append('\n');
        if (timeline) text.Append("\nBusiest days:");
        foreach (var p in real.OrderByDescending(p => p.Value).Take(5)) text.Append($"\n- {Label(p.Label)}: **{Amount(p.Value)}**{unit}").Append(sum is > 0 ? $" ({Math.Round(p.Value * 100 / sum.Value, 1).ToString("0.#", CultureInfo.InvariantCulture)}%)" : "");
        if (person is not null && real.FindIndex(p => Same(p.Label, person)) is >= 0 and var at) text.Append($"\n\n{Tidy(real[at].Label)} is number **{at + 1}** of {N(groups)}.");
        if (pieSkipped) text.Append($"\n\nI left out the pie chart: {Name(value!).ToLowerInvariant()} does not add up to a whole, so the slices would mislead.");
        return text.ToString();
    }

    private static string Tidy(string label) => Regex.Replace(label.Trim(), @"\s+", " ");

    private static readonly Regex Courtesy = new(@"^\W*(thanks?( you)?( so much| a lot)?|ok(ay)?( thanks?)?|great|good|nice|perfect|shukriya|dhanyavad|theek hai|धन्यवाद|शुक्रिया)\W*$", Rx);

    public static bool IsCourtesy(string text) => Courtesy.IsMatch(text);

    private static bool IsRest(ChatPoint p) => p.Label.StartsWith("Others (", StringComparison.Ordinal);

    private static string Squash(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>"picker 1" is picker1@godrejwms and "Picker 1", but not picker 12.</summary>
    public static bool Same(string? name, string person) => name is not null && (Squash(name.Split('@')[0]) == Squash(person.Split('@')[0]) || name.Equals(person, StringComparison.OrdinalIgnoreCase));

    /// <summary>One person's figures, named exactly as the portal means them. Rows must be the report for all pickers, so the rank can be given.</summary>
    public static string? Profile(IReadOnlyList<JsonObject> rows, string person, string? period)
    {
        string? V(JsonObject r, string c) => r[c]?.ToString() is { Length: > 0 } v ? v : null;
        decimal D(JsonObject r, string c) => decimal.TryParse(V(r, c), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0;
        var ranked = rows.OrderByDescending(r => D(r, "Boxes")).ToList();
        var at = ranked.FindIndex(r => Same(V(r, "Full Name"), person) || Same(V(r, "User Name"), person));
        if (at < 0) return null;

        var me = ranked[at];
        var text = new StringBuilder($"**{V(me, "Full Name") ?? V(me, "User Name")}**").Append(period is null ? "" : $" ({period})").Append(" - number ").Append($"**{at + 1}** of {ranked.Count} by boxes picked.\n");
        text.Append($"\n- Picked **{N(D(me, "Boxes"))}** boxes in **{N(D(me, "Orders"))}** orders ({N(D(me, "Items"))} items, {N(D(me, "Locations"))} locations)");
        text.Append($"\n- **{V(me, "Share Percent") ?? "0"}%** of all boxes picked by pickers in this period");
        text.Append($"\n- Active on {N(D(me, "Active Days"))} days, **{N(D(me, "Boxes Per Active Day"))}** boxes per active day");
        if (V(me, "Average Response") is { } response) text.Append($"\n- Average response time: {response.Replace("(working ", "(", StringComparison.Ordinal).Replace(")", " in working hours)", StringComparison.Ordinal)}");
        text.Append($"\n- Short picks: {N(D(me, "Short Picks"))}, skipped picks: {N(D(me, "Skipped Picks"))}");
        return text.ToString();
    }

    /// <summary>Who is best (or worst). "Fastest" can mean two things that often name different people, so both are given, with how much work each is based on.</summary>
    public static string? Ranking(IReadOnlyList<JsonObject> rows, bool worst, string? period)
    {
        static decimal? D(JsonObject r, string c) => decimal.TryParse(r[c]?.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
        static int? Minutes(JsonObject r) => Regex.Match(r["Average Response"]?.ToString() ?? "", @"^(?:(\d+)h)?\s*(?:(\d+)m)?") is { Success: true, Length: > 0 } m
            ? (m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 : 0) + (m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0) : null;
        static string Who(JsonObject r) => Tidy(r["Full Name"]?.ToString() ?? r["User Name"]?.ToString() ?? "?");
        var worked = rows.Where(r => D(r, "Orders") > 0 && D(r, "Boxes Per Active Day") is not null).ToList();
        if (worked.Count == 0) return null;

        var byBoxes = (worst ? worked.OrderBy(r => D(r, "Boxes Per Active Day")) : worked.OrderByDescending(r => D(r, "Boxes Per Active Day"))).Take(3);
        var timed = worked.Where(r => Minutes(r) is not null).ToList();
        var byTime = (worst ? timed.OrderByDescending(Minutes) : timed.OrderBy(Minutes)).Take(3);
        string Line(JsonObject r, int i, string figure) => $"\n{i + 1}. {Who(r)}: **{figure}** ({N(D(r, "Boxes") ?? 0)} boxes, {N(D(r, "Orders") ?? 0)} orders)";
        var text = new StringBuilder($"It depends on the measure{(period is null ? "" : $" ({period})")}:\n\n**{(worst ? "Fewest" : "Most")} boxes per active day**");
        foreach (var (r, i) in byBoxes.Select((r, i) => (r, i))) text.Append(Line(r, i, N(D(r, "Boxes Per Active Day")!.Value)));
        if (timed.Count > 0) text.Append($"\n\n**{(worst ? "Longest" : "Shortest")} average response time**");
        foreach (var (r, i) in byTime.Select((r, i) => (r, i))) text.Append(Line(r, i, Regex.Replace(r["Average Response"]!.ToString(), @"\s*\(.*", "")));
        return text.ToString();
    }

    /// <summary>"Period=2026-11-24 to 2026-12-23, ..." as "24 Nov to 23 Dec 2026".</summary>
    public static string? Period(string? stats) =>
        Regex.Match(stats ?? "", @"Period=(\d{4}-\d\d-\d\d) to (\d{4}-\d\d-\d\d)") is { Success: true } m
        && DateOnly.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var a) && DateOnly.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out var b)
            ? $"{a.ToString(a.Year == b.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture)} to {b.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}" : null;

    /// <summary>Fetches, draws and words the request. Null when it cannot be done this way; the model then takes over.</summary>
    public static async Task<(string Text, JsonObject Args)?> RunAsync(ReportRequest request, JsonObject args, string text, IAiToolbox toolbox, IReadOnlyCollection<string> tools, CancellationToken ct)
    {
        var report = args["report"]!.ToString();
        var person = request.Person || (People.Contains(report) && args["search"] is not null) ? args["search"]?.ToString() : null;
        var fetch = (JsonObject)args.DeepClone();
        if (person is not null) fetch.Remove("search");   // compared with everyone; see Profile

        var output = await toolbox.ExecuteAsync("run_report", fetch.ToJsonString(), ct);
        if (output.StartsWith("Error", StringComparison.Ordinal) || JsonNode.Parse(output) is not JsonObject o || o["result_id"]?.ToString() is not { } id) return null;
        var columns = (o["columns"] as JsonArray)?.Select(c => c!.ToString()).ToList() ?? [];
        var rows = (o["rows"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var count = int.TryParse(o["total_rows"]?.ToString(), out var n) ? n : 0;
        var period = Period(o["stats"]?.ToString());
        if (count == 0) return ("There is no data for " + (Shapes.TryGetValue(report, out var empty) ? empty.Title.ToLowerInvariant() : "this") + (period is null ? "" : $" from {period}") + "."
            + (args["from_date"] is not null && People.Contains(report) ? " Without a period I show the last 30 days." + "\n[[next]] Show the performance of all pickers" : ""), args);

        var parts = new List<string>();
        if (person is not null && !request.Charts)
        {
            if (Profile(rows, person, period) is not { } profile) return ($"I couldn't find **{person}** in this report" + (period is null ? "" : $" for {period}") + $". It covers people with the picker role: {string.Join(", ", rows.Take(12).Select(r => r["Full Name"]?.ToString()))}.", args);
            parts.Add(profile);
        }

        if (request.Ranking && !request.Charts)
        {
            if (Ranking(rows, Worst.IsMatch(text), period) is not { } ranking) return null;
            parts.Add(ranking);
        }

        if (request.Charts || (request.Table && Shapes.ContainsKey(report)))
        {
            if (Columns(report, columns, text) is not var (label, value, title)) return null;
            var kinds = new List<string>();
            if (request.Bar || !request.Charts) kinds.Add("bar");
            var pieSkipped = request.Pie && !AddsUp(value);
            if (request.Pie && !pieSkipped) kinds.Add("pie");
            if (kinds.Count == 0) kinds.Add("bar");
            var groups = 0;
            IReadOnlyList<ChatPoint>? points = null;
            foreach (var kind in kinds)
            {
                var call = new JsonObject { ["result_id"] = id, ["title"] = title, ["chart"] = kind, ["label_column"] = label };
                if (value is not null) call["value_column"] = value;
                if (label == "Day") call["top_n"] = 20;
                var shown = await toolbox.ExecuteAsync("show_chart", call.ToJsonString(), ct);
                if (shown.StartsWith("Error", StringComparison.Ordinal)) return null;
                if (Regex.Match(shown, @"of (\d+) groups") is { Success: true } g) groups = int.Parse(g.Groups[1].Value, CultureInfo.InvariantCulture);
                points ??= toolbox.Attachments.LastOrDefault(a => a.Type == kind)?.Points;
            }

            if (points is null) return ("Here is the chart you asked for.", args);
            decimal? total = value is not null && decimal.TryParse(o["totals_of_all_rows"]?[value]?.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var t) ? t : null;
            parts.Add(ChartText(title, value, points, Math.Max(groups, points.Count), total, pieSkipped, period, person));
        }

        if (request.Table || ((request.Person || request.Ranking) && !request.Charts))
        {
            var table = new JsonObject { ["result_id"] = id, ["title"] = Shapes.TryGetValue(report, out var s) ? s.Title : "Result", ["max_rows"] = 50 };
            if (!(await toolbox.ExecuteAsync("show_table", table.ToJsonString(), ct)).StartsWith("Error", StringComparison.Ordinal) && parts.Count == 0) parts.Add($"Here is the table: **{N(count)}** rows.");
        }

        if (request.Export)
        {
            if (!tools.Contains("export_file")) parts.Add("You are not allowed to export files, so I can only show the data here.");
            else
            {
                var file = await toolbox.ExecuteAsync("export_file", new JsonObject { ["result_id"] = id, ["format"] = Regex.IsMatch(text, @"\bcsv\b", Rx) ? "csv" : "xlsx", ["file_name"] = report }.ToJsonString(), ct);
                if (file.StartsWith("Error", StringComparison.Ordinal)) return null;
                parts.Add($"The file with all **{N(count)}** rows is ready to download.");
            }
        }

        if (parts.Count == 0) return null;
        var next = new List<string>();
        if (!request.Charts) next.Add("Show this as a bar chart and pie chart");
        if (!request.Export && tools.Contains("export_file")) next.Add("Export this to Excel");
        if (person is not null) next.Add("Show the performance of all pickers");
        return (string.Join("\n\n", parts) + (next.Count > 0 ? "\n[[next]] " + string.Join(" | ", next) : ""), args);
    }
}
