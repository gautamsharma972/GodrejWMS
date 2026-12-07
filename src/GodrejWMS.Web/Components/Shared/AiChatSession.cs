using Microsoft.JSInterop;
using GodrejWMS.Application.Features.Reports.Chat;

namespace GodrejWMS.Web.Components.Shared;

public sealed record AiChatTurn(string Role, string Text, IReadOnlyList<ChatAttachment> Attachments, bool IsError = false, IReadOnlyList<string>? Suggestions = null)
{
    /// <summary>Photos sent with this message. Not saved in the browser tab: they are too large for it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ChatImage>? Images { get; init; }
}

/// <summary>The conversation, kept for the whole browser session (one per circuit). The chat window, the full-screen page and the search bar all
/// share it, so opening full screen, closing the window or navigating never loses the chat. "New chat" clears it.</summary>
public sealed class AiChatSession
{
    public List<AiChatTurn> Turns { get; } = [];

    /// <summary>"done" / "cancelled" per confirmation card, so a card keeps showing its outcome.</summary>
    public Dictionary<string, string> ActionState { get; } = [];

    public string Draft { get; set; } = "";

    /// <summary>Whether the small chat window is open (kept so it reopens when you leave full screen).</summary>
    public bool WidgetOpen { get; set; }

    /// <summary>The page (relative URL) to return to when leaving the full-screen chat; null means the dashboard.</summary>
    public string? ReturnUrl { get; set; }

    /// <summary>True once the chat saved in this browser tab (if any) has been loaded back, so it is restored only once per page load.</summary>
    public bool Restored { get; set; }

    /// <summary>Raised when the chat was replaced from the browser's saved copy, so open chat views redraw.</summary>
    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();

    public void Clear()
    {
        Turns.Clear();
        ActionState.Clear();
        Draft = "";
    }

    // ---- Saved copy in the browser tab (sessionStorage): survives a page refresh, gone when the tab is closed ----
    private const int MaxSavedChars = 1_500_000;

    private sealed record Saved(List<AiChatTurn> Turns, Dictionary<string, string> ActionState, bool WidgetOpen);

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public string Serialize()
    {
        var turns = Turns.ToList();
        while (true)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new Saved(turns, ActionState, WidgetOpen), Json);
            // Browsers allow ~5 MB per tab; drop the oldest messages first so the newest are never lost.
            if (json.Length <= MaxSavedChars || turns.Count <= 2) return json;
            turns.RemoveRange(0, Math.Max(1, turns.Count / 4));
        }
    }

    public async Task SaveAsync(Microsoft.JSInterop.IJSRuntime js, string? userId)
    {
        if (string.IsNullOrEmpty(userId)) return;
        try { await js.InvokeVoidAsync("godrejWms.chatSave", "nexa-chat:" + userId, Serialize()); }
        catch (Exception ex) when (ex is Microsoft.JSInterop.JSException or InvalidOperationException or TaskCanceledException) { }
    }

    /// <summary>"New chat": clears the conversation, forgets the saved copy and redraws every open chat view.</summary>
    public async Task StartNewAsync(IJSRuntime js, string? userId)
    {
        Clear();
        await ForgetAsync(js, userId);
        NotifyChanged();
    }

    public async Task ForgetAsync(Microsoft.JSInterop.IJSRuntime js, string? userId)
    {
        if (string.IsNullOrEmpty(userId)) return;
        try { await js.InvokeVoidAsync("godrejWms.chatForget", "nexa-chat:" + userId); }
        catch (Exception ex) when (ex is Microsoft.JSInterop.JSException or InvalidOperationException or TaskCanceledException) { }
    }

    /// <summary>Loads a saved copy in front of anything already typed in this page load. Bad or old data is ignored.</summary>
    public void Restore(string? json)
    {
        Restored = true;
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<Saved>(json, Json);
            if (saved is null) return;
            Turns.InsertRange(0, saved.Turns);
            foreach (var (id, state) in saved.ActionState) ActionState.TryAdd(id, state);
            if (saved.WidgetOpen) WidgetOpen = true;
            NotifyChanged();
        }
        catch (System.Text.Json.JsonException)
        {
        }
    }
}
