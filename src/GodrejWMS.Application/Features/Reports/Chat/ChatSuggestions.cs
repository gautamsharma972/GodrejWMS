using System.Text.RegularExpressions;

namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>The assistant ends an answer with one line "[[next]] question | question | question". This pulls that line out of the text
/// and returns the questions as suggestions, so the user never sees the marker.</summary>
public static partial class ChatSuggestions
{
    public const int MaxSuggestions = 3;
    private const int MaxLength = 90;

    public static (string Text, IReadOnlyList<string> Suggestions) Split(string? text)
    {
        if (string.IsNullOrEmpty(text)) return ("", []);
        var suggestions = new List<string>();
        var clean = Marker().Replace(text, m =>
        {
            foreach (var q in m.Groups[1].Value.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = q.Trim().Trim('"', '\'', '`');
                if (trimmed.Length is >= 3 and <= MaxLength && !suggestions.Contains(trimmed, StringComparer.OrdinalIgnoreCase)) suggestions.Add(trimmed);
            }

            return "";
        });
        return (clean.TrimEnd(), [.. suggestions.Take(MaxSuggestions)]);
    }

    [GeneratedRegex(@"(?im)^[ \t]*\[\[next\]\][ \t]*(.*)$\r?\n?")]
    private static partial Regex Marker();
}
