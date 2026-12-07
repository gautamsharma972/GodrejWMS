using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GodrejWMS.Infrastructure.Services;

/// <summary>
/// The same portal chat as <see cref="ClaudeChatService"/>, on OpenAI's Responses API. It uses the
/// identical <see cref="IAiToolbox"/>, so permissions, tools and limits behave exactly the same - only the
/// model behind the loop differs. Follow-up rounds continue the stored response (previous_response_id) so
/// reasoning state and cached prompt tokens carry over; note OpenAI retains stored responses for a limited time.
/// </summary>
public sealed class OpenAiChatService(HttpClient http, IOptions<AiOptions> options, ILogger<OpenAiChatService> logger, IAiUsageRecorder recorder, IAiScheduleClock scheduleClock) : IAiChatService
{
    private readonly AiOptions _options = options.Value;

    // Same instructions as the Claude chat so the two providers are compared like for like.
    private static readonly string SystemPrompt = ClaudeChatService.BuildSystemPrompt();

    /// <summary>Current date AND time in the organization's time zone, so "in 10 minutes" and "tomorrow at 8" can be worked out.</summary>
    private string Local(DateTimeOffset now) => $"{TimeZoneInfo.ConvertTime(now, scheduleClock.Zone):yyyy-MM-dd HH:mm} {scheduleClock.Zone.Id}";

    private sealed class Totals { public int In, Out, Cached, Rounds; }

    public async Task<ChatReply> ChatAsync(IReadOnlyList<ChatMessage> messages, IAiToolbox toolbox, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var totals = new Totals();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Exception? failure = null;
        try
        {
            return await RunAsync(messages, toolbox, now, totals, cancellationToken);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            if (totals.Rounds > 0 || failure is not null)
            {
                await recorder.RecordAsync(new AiUsageRecord("chat", _options.OpenAiChatModel, totals.In, totals.Out, totals.Cached, 0, totals.Rounds, (int)clock.ElapsedMilliseconds,
                    AiPricing.Cost(_options, _options.OpenAiChatModel, totals.In, totals.Out, totals.Cached, 0, inputIncludesCached: true), failure is null, failure?.Message), CancellationToken.None);
            }
        }
    }

    private async Task<ChatReply> RunAsync(IReadOnlyList<ChatMessage> messages, IAiToolbox toolbox, DateTimeOffset now, Totals totals, CancellationToken cancellationToken)
    {
        var specs = await toolbox.GetToolsAsync(cancellationToken);
        if (specs.Count == 0)
        {
            return new ChatReply("I don't have any portal data I can look up for your role yet.", []);
        }

        var key = !string.IsNullOrWhiteSpace(_options.OpenAiApiKey) ? _options.OpenAiApiKey : Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new AiAssistantUnavailableException("The AI assistant is not configured (missing API key).");
        }

        var tools = new JsonArray();
        foreach (var s in specs)
        {
            tools.Add(new JsonObject
            {
                ["type"] = "function",
                ["name"] = s.Name,
                ["description"] = s.Description,
                ["parameters"] = JsonNode.Parse(s.SchemaJson),
            });
        }

        // Round 1 carries the whole (trimmed) conversation; today's date rides in the newest user message.
        var input = new JsonArray();
        for (var i = 0; i < messages.Count; i++)
        {
            var text = i == messages.Count - 1 ? $"[Now: {Local(now)}]\n{messages[i].Text}" : messages[i].Text;
            JsonNode content = text;
            if (messages[i].Images is { Count: > 0 } images)
            {
                var parts = new JsonArray();
                foreach (var image in images)
                {
                    parts.Add(new JsonObject { ["type"] = "input_image", ["image_url"] = $"data:{image.MediaType};base64,{image.Data}" });
                }

                parts.Add(new JsonObject { ["type"] = "input_text", ["text"] = text });
                content = parts;
            }

            input.Add(new JsonObject { ["role"] = messages[i].Role, ["content"] = content });
        }

        string? previousId = null;
        var lastText = "";
        for (var round = 0; round < Math.Max(1, _options.ChatMaxToolRounds); round++)
        {
            var body = new JsonObject
            {
                ["model"] = _options.OpenAiChatModel,
                ["instructions"] = SystemPrompt + "\n" + OllamaAiAssistantService.DomainGlossary,
                ["input"] = input,
                ["tools"] = tools.DeepClone(),
                // The last allowed round must be a written answer, so the user never ends on "I had to stop".
                ["tool_choice"] = round == Math.Max(1, _options.ChatMaxToolRounds) - 1 ? "none" : "auto",
                ["reasoning"] = new JsonObject { ["effort"] = _options.OpenAiReasoningEffort },
                ["max_output_tokens"] = 4096,
            };
            if (previousId is not null) body["previous_response_id"] = previousId;

            JsonNode response = await PostAsync(body, key, cancellationToken);
            previousId = response["id"]?.GetValue<string>();

            var usage = response["usage"];
            totals.Rounds++;
            totals.In += usage?["input_tokens"]?.GetValue<int>() ?? 0;
            totals.Out += usage?["output_tokens"]?.GetValue<int>() ?? 0;
            totals.Cached += usage?["input_tokens_details"]?["cached_tokens"]?.GetValue<int>() ?? 0;
            logger.LogInformation("AI chat round {Round}: model={Model} in={In} out={Out} cached={Cached} reasoning={Reasoning}",
                round + 1, response["model"]?.GetValue<string>(), usage?["input_tokens"], usage?["output_tokens"],
                usage?["input_tokens_details"]?["cached_tokens"], usage?["output_tokens_details"]?["reasoning_tokens"]);

            var calls = new List<(string CallId, string Name, string Args)>();
            var text = new List<string>();
            foreach (var item in response["output"]?.AsArray() ?? [])
            {
                switch (item?["type"]?.GetValue<string>())
                {
                    case "message":
                        foreach (var part in item["content"]?.AsArray() ?? [])
                        {
                            if (part?["type"]?.GetValue<string>() == "output_text" && part["text"]?.GetValue<string>() is { } t) text.Add(t);
                        }

                        break;
                    case "function_call":
                        calls.Add((item["call_id"]!.GetValue<string>(), item["name"]!.GetValue<string>(), item["arguments"]?.GetValue<string>() ?? "{}"));
                        break;
                }
            }

            lastText = string.Join("\n", text).Trim();
            if (calls.Count == 0)
            {
                return new ChatReply(lastText.Length > 0 ? lastText : "Sorry, I couldn't put an answer together. Please try rephrasing.", toolbox.Attachments);
            }

            // Later rounds only send the tool outputs; the stored response supplies everything before them.
            input = new JsonArray();
            foreach (var (callId, name, args) in calls)
            {
                var output = await toolbox.ExecuteAsync(name, args, cancellationToken);
                logger.LogInformation("AI tool {Tool} args={Args} -> {Result}", name, Clip(args, 300), Clip(output, 160));
                input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = callId, ["output"] = output });
            }
        }

        var note = "I had to stop before finishing - please ask a narrower question.";
        return new ChatReply(lastText.Length > 0 ? lastText + "\n\n" + note : note, toolbox.Attachments);
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + "...";

    private async Task<JsonNode> PostAsync(JsonObject body, string key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/responses") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", key);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "OpenAI call failed");
            throw new AiAssistantUnavailableException("The AI assistant is temporarily unavailable. Please try again shortly.", ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("OpenAI returned {Status}: {Body}", (int)response.StatusCode, text.Length > 600 ? text[..600] : text);
                throw new AiAssistantUnavailableException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "The AI assistant is not configured correctly (invalid API key).",
                    HttpStatusCode.TooManyRequests => "The AI service is busy or out of credit. Please try again shortly.",
                    _ => "The AI assistant is temporarily unavailable. Please try again shortly.",
                });
            }

            return JsonNode.Parse(text) ?? throw new AiAssistantUnavailableException("The AI assistant returned an empty answer.");
        }
    }
}

/// <summary>The one-shot report picker isn't available on the OpenAI provider (the chat replaces it).</summary>
public sealed class UnavailableAssistantService : IAiAssistantService
{
    public Task<AiReportPlan> PlanReportQueryAsync(string question, DateTimeOffset now, IReadOnlyList<AiTarget> allowedTargets, CancellationToken cancellationToken) =>
        throw new AiAssistantUnavailableException("Please use AI Chat.");

    public Task<string> SummarizeAsync(string question, string targetName, IReadOnlyList<IReadOnlyDictionary<string, string>> rows,
        int totalCount, string? extraContext, CancellationToken cancellationToken) =>
        throw new AiAssistantUnavailableException("Please use AI Chat.");
}
