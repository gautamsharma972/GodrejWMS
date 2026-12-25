// Task-by-task check of the local (Ollama) chat: the REAL tool list and prompt, canned data, nothing saved, no database.
//   dotnet run -- dump | dotnet run -- cases.json results.json [filter] [model]
using System.Text.Json;
using System.Text.Json.Nodes;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

if (args[0] == "dump")
{
    foreach (var s in await new EvalToolbox([]).GetToolsAsync(default)) Console.WriteLine($"## {s.Name} desc={s.Description.Length} schema={s.SchemaJson.Length}\n{s.Description}\n");
    return;
}

var options = new AiOptions();
if (args.Length > 3) options.OllamaChatModel = args[3];
using var http = new HttpClient(new Trace { InnerHandler = new HttpClientHandler() }) { BaseAddress = new Uri(options.OllamaBaseUrl + "/"), Timeout = TimeSpan.FromSeconds(300) };
var chat = new OllamaChatService(http, Options.Create(options), NullLogger<OllamaChatService>.Instance, new NoRecorder(), new India(), new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()));
var now = new DateTimeOffset(2026, 12, 23, 4, 30, 0, TimeSpan.Zero);   // 10:00 in India
var results = new JsonArray();
int pass = 0, total = 0;
foreach (var c in JsonNode.Parse(File.ReadAllText(args[0]))!.AsArray())
{
    var id = c!["id"]!.GetValue<string>();
    if (args.Length > 2 && args[2] != "*" && !args[2].Split(',').Any(id.Contains)) continue;
    var box = new EvalToolbox(c["deny"]?.AsArray().Select(x => x!.GetValue<string>()).ToArray() ?? []);
    var turns = c["turns"]!.AsArray().Select((t, i) => new ChatMessage(i % 2 == 0 ? "user" : "assistant", t!.GetValue<string>(),
        i == 0 && c["photo"] is { } f ? [new ChatImage("image/jpeg", Convert.ToBase64String(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, f.GetValue<string>()))))] : null)).ToList();
    var clock = System.Diagnostics.Stopwatch.StartNew();
    string text;
    try { text = (await chat.ChatAsync(turns, box, now, default)).Text; } catch (Exception ex) { text = "EXCEPTION " + ex.Message; }
    var why = Judge(c, box, text);
    total++; if (why is null) pass++;
    Console.WriteLine($"{(why is null ? "PASS" : "FAIL")} {id} {clock.Elapsed.TotalSeconds:0.0}s {why}");
    results.Add(new JsonObject { ["id"] = id, ["ok"] = why is null, ["why"] = why, ["secs"] = Math.Round(clock.Elapsed.TotalSeconds, 1), ["text"] = text,
        ["calls"] = new JsonArray([.. box.Calls.Select(x => (JsonNode)$"{x.Name} {x.Args} => {(x.Output.Length > 200 ? x.Output[..200] : x.Output)}")]) });
    File.WriteAllText(args[1], results.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
}
Console.WriteLine($"{pass}/{total}");

// expect: tool (any of "a|b"), args (must match), step + fields for preview_plan, "none" = no tool, "noplan" = must not prepare a change; says = text needed (any of).
static string? Judge(JsonNode c, EvalToolbox box, string text)
{
    if (text.StartsWith("EXCEPTION")) return text;
    var e = c["expect"]!;
    var plans = box.Calls.Where(x => x.Name == "preview_plan" && !x.Output.StartsWith("Error")).ToList();
    if (e["none"] is not null && box.Calls.Count > 0) return "called " + box.Calls[0].Name;
    if (e["noplan"] is not null && plans.Count > 0) return "prepared a change: " + plans[0].Args;
    if (e["says"] is { } says && !says.GetValue<string>().Split('|').Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))) return "answer lacks " + says;
    if (e["all"] is JsonArray all && all.Select(x => x!.GetValue<string>()).Where(x => !text.Contains(x, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } lost) return "answer lacks " + string.Join(", ", lost);
    if (e["lacks"] is JsonArray never && never.Select(x => x!.GetValue<string>()).FirstOrDefault(x => text.Contains(x, StringComparison.OrdinalIgnoreCase)) is { } bad) return "answer contains " + bad;
    if (e["step"] is { } step)
    {
        if (plans.Count == 0) return "no valid plan; calls: " + string.Join(" ; ", box.Calls.Select(x => x.Name + x.Args + (x.Output.StartsWith("Error") ? " -> " + x.Output : "")));
        var steps = plans.SelectMany(p => JsonNode.Parse(p.Args)!["steps"]!.AsArray()).ToList();
        foreach (var want in step.GetValue<string>().Split('+'))
            if (steps.All(s => s!["type"]?.ToString() != want)) return $"wanted {want}, got {string.Join(",", steps.Select(s => s!["type"]))}";
        var allowed = step.GetValue<string>().Split('+');
        if (steps.FirstOrDefault(s => !allowed.Contains(s!["type"]?.ToString())) is { } extra) return "extra step " + extra.ToJsonString();
        var last = plans[^1];
        return Match(e["fields"], JsonNode.Parse(last.Args)!["steps"]!.AsArray().Select(s => s!).ToList());
    }

    if (e["tool"] is { } tool)
    {
        var names = tool.GetValue<string>().Split('|');
        var hits = box.Calls.Where(x => names.Contains(x.Name) && !x.Output.StartsWith("Error")).Select(x => JsonNode.Parse(x.Args)!).ToList();
        if (hits.Count == 0) return "no " + tool + "; calls: " + string.Join(" ; ", box.Calls.Select(x => x.Name + x.Args));
        return Match(e["args"], hits);
    }

    return null;
}

static string? Match(JsonNode? want, List<JsonNode> got)
{
    if (want is null) return null;
    static string N(string? s) => new((s ?? "").ToLowerInvariant().Where(ch => !char.IsWhiteSpace(ch)).ToArray());
    string? Bad(JsonNode g) => want.AsObject().Where(p => !p.Value!.ToString().Split("||").Any(o => N(g[p.Key]?.ToString()) == N(o) || (o.StartsWith('~') && N(g[p.Key]?.ToString()).Contains(N(o[1..])))))
        .Select(p => $"{p.Key}={g[p.Key]?.ToJsonString() ?? "-"} (want {p.Value})").FirstOrDefault();
    return got.Any(g => Bad(g) is null) ? null : Bad(got[^1]);
}

/// <summary>TRACE=file writes every request and reply, to see what the model really said.</summary>
sealed class Trace : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
    {
        var body = await r.Content!.ReadAsStringAsync(c);
        var reply = await base.SendAsync(r, c);
        if (Environment.GetEnvironmentVariable("TRACE") is { } f) File.AppendAllText(f, body + "\n" + await reply.Content.ReadAsStringAsync(c) + "\n");
        return reply;
    }
}

sealed class NoRecorder : IAiUsageRecorder { public Task RecordAsync(AiUsageRecord r, CancellationToken c) => Task.CompletedTask; }
sealed class India : IAiScheduleClock { public TimeZoneInfo Zone => TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"); }
sealed class Grants(string[] deny) : IPermissionService
{
    public Task<bool> HasPermissionAsync(string key, CancellationToken c = default) => Task.FromResult(!deny.Any(key.StartsWith));
}

/// <summary>Real tool specs for a user with every permission except <paramref name="deny"/>; execution is canned.</summary>
sealed class EvalToolbox(string[] deny) : IAiToolbox
{
    private readonly AiToolbox _real = new(null!, new Grants(deny), null!, null!, null!, null!, null!, null!, null!, null!);
    public List<(string Name, string Args, string Output)> Calls { get; } = [];
    public IReadOnlyList<ChatAttachment> Attachments => [];
    public void Reset() { }
    public Task<IReadOnlyList<AiToolSpec>> GetToolsAsync(CancellationToken c) => _real.GetToolsAsync(c);

    public async Task<string> ExecuteAsync(string name, string argumentsJson, CancellationToken c)
    {
        var a = JsonNode.Parse(argumentsJson)!;
        string output;
        if ((await GetToolsAsync(c)).FirstOrDefault(t => t.Name == name) is not { } spec) output = "Error: unknown tool.";
        else output = name switch
        {
            "run_report" => Report(a, spec),
            "show_table" => Known(a) ?? "Table shown to the user (3 of 3 rows).",
            "show_chart" => Known(a) ?? "Chart shown to the user.",
            "export_file" => Known(a) ?? "File ready: a download button is shown to the user.",
            "aggregate" => Known(a) ?? """{"result_id":"r2","total_rows":2,"columns":["Warehouse","sum of Quantity"],"rows":[["W1",65],["W2",30]]}""",
            "find_master_data" => a["kind"]?.ToString() switch
            {
                "adjustment_reason" => "COUNT - Count difference\nWRONGSKU - Wrong SKU booked\nWRONGPKM - Wrong PKM booked",
                "movement_reason" => "REORG - Rack reorganization\nCONSOL - Stock consolidation\nSPACE - Space optimization",
                "brand" => "GK - Good Knight\nHIT - HIT\nCIN - Cinthol", "aop" => "AOP1 - Coils\nAOP2 - Liquids", "design_type" => "D10 - Standard carton",
                "season" => "RAINY - Rainy\nSUMMER - Summer\nWINTER - Winter", _ => "FAST - Fast moving\nSLOW - Slow moving",
            },
            "preview_import" => "NOTHING HAS BEEN SAVED. A confirmation card with Confirm and Cancel buttons is now shown to the user. Problems found: 1.\nSheet1: will create GRN-1 - ok\nmaterial 5: asked 10, placed 8 - no space",
            "preview_plan" => Plan(a, spec),
            _ => "Error: unknown tool.",
        };
        Calls.Add((name, argumentsJson, output));
        return output;
    }

    private string? Known(JsonNode a) => a["result_id"]?.ToString() is "r1" or "r2" && Calls.Any(x => x.Name == "run_report") ? null : "Error: unknown result_id. Call run_report first.";

    private static string Report(JsonNode a, AiToolSpec spec)
    {
        var r = a["report"]?.ToString() ?? "";
        if (!JsonNode.Parse(spec.SchemaJson)!["properties"]!["report"]!["enum"]!.AsArray().Any(x => x!.ToString() == r)) return "Error: that report is not available for this user's role. Tell the user you can't help with it.";
        var (cols, rows) = r switch
        {
            "MaterialSearch" when a["search"]?.ToString() is { } m => ("Material,Description", m.StartsWith("4006") ? $"[{m},\"Known material\"]" : ""),
            "InventoryAdjustments" => ("Id,Location,Material,System,Counted,Status", "[812,\"A-01-01\",40063613,40,35,\"Pending\"]"),
            "InwardUnsavedLines" => ("Id,Grn,Code,Quantity,Reason", "[55,\"GRN-20261220-000004\",\"4006361X\",30,\"Unknown material\"]"),
            "CycleCountBatches" => ("BatchNumber,Warehouse,Racks,Status,From,To", "[\"CC-20261222-000003\",\"WH1\",\"A,B\",\"Started\",\"2026-12-22 09:00\",\"2026-12-23 18:00\"]"),
            _ => ("Warehouse,Location,Material,Description,PKM,Quantity,Reference,Status",
                "[\"WH1\",\"A-01-01\",40063613,\"GK COIL 10H\",\"NOV|2026\",40,\"GRN-20261220-000004\",\"Pending\"],[\"WH1\",\"B-02-01\",40063613,\"GK COIL 10H\",\"OCT|2026\",25,\"PO-20261221-000007\",\"Pending\"],[\"WH2\",\"C-03-01\",40063700,\"HIT CIK 125\",\"NOV|2026\",30,\"PO-20261221-000008\",\"Ok\"]"),
        };
        return $$"""{"result_id":"r1","report":"{{r}}","total_rows":{{rows.Split("],[").Length}},"columns":["{{cols.Replace(",", "\",\"")}}"],"rows":[{{rows}}]}""";
    }

    /// <summary>The toolbox's own required-field check (AiPlanSteps.Missing), then a card - nothing is executed.</summary>
    private static string Plan(JsonNode a, AiToolSpec spec)
    {
        if (a["steps"] is not JsonArray { Count: > 0 } steps) return "Error: steps must list 1 to 10 steps.";
        var types = JsonNode.Parse(spec.SchemaJson)!["properties"]!["steps"]!["items"]!["properties"]!["type"]!["enum"]!.AsArray().Select(x => x!.ToString()).ToHashSet();
        var problems = new List<string>();
        foreach (var s in steps)
        {
            using var doc = JsonDocument.Parse(s!.ToJsonString());
            var type = s is JsonObject ? s["type"]?.ToString() : null;
            if (type is null || !types.Contains(type)) { problems.Add($"'{type}' is not available for this user"); continue; }
            var missing = AiPlanSteps.Missing(AiPlanSteps.Find(type)!, doc.RootElement);
            if (missing.Count > 0) problems.Add($"({type}): still missing from the user: {string.Join(", ", missing)}");
        }
        return problems.Count > 0 ? "Error: " + string.Join("; ", problems) + ". Ask the user for these; do not guess."
            : "NOTHING HAS BEEN SAVED. A confirmation card with Confirm and Cancel buttons is now shown. Read the card back to the user in plain words. Then ask them to press Confirm. You cannot confirm for them.";
    }
}
