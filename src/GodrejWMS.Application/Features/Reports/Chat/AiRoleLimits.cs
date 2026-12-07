namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>Ask Nexa messages allowed per user per hour, by role. Set by a Platform Admin; a role with no limit set gets
/// <see cref="DefaultPerHour"/>, and a limit of 0 means "no limit". Stored as one text value ("Supervisor=30;Pickers=10;Superadmin=0").</summary>
public static class AiRoleLimits
{
    public const int Max = 10000;

    /// <summary>What a role gets when the Platform Admin has not set a limit for it.</summary>
    public const int DefaultPerHour = 5;

    public static Dictionary<string, int> Parse(string? stored)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (stored ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var i = part.LastIndexOf('=');
            if (i > 0 && int.TryParse(part[(i + 1)..], out var n) && n is >= 0 and <= Max) map[part[..i].Trim()] = n;
        }

        return map;
    }

    public static string Serialize(IEnumerable<KeyValuePair<string, int>> limits) =>
        string.Join(';', limits.Where(l => l.Value is >= 0 and <= Max && l.Key.Length > 0 && !l.Key.Contains(';') && !l.Key.Contains('='))
            .OrderBy(l => l.Key, StringComparer.OrdinalIgnoreCase).Select(l => $"{l.Key.Trim()}={l.Value}"));

    /// <summary>The hourly cap for someone with these roles: null = no cap. A role without an entry gets the default; 0 = no cap;
    /// with several roles the most generous one counts.</summary>
    public static int? For(IReadOnlyCollection<string> roles, IReadOnlyDictionary<string, int> limits)
    {
        if (roles.Count == 0) return DefaultPerHour;
        var best = 0;
        foreach (var role in roles)
        {
            var n = limits.TryGetValue(role, out var set) ? set : DefaultPerHour;
            if (n == 0) return null;
            best = Math.Max(best, n);
        }

        return best;
    }
}
