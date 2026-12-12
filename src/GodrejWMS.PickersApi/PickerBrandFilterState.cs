using System.Collections.Concurrent;
using GodrejWMS.Application.Features.Inward.Dtos;

namespace GodrejWMS.PickersApi;

/// <summary>
/// Remembers, per user, the brand filter chosen on the Picker Put-away queue, so a GRN opened from that queue lists only the chosen
/// brands' locations - without the installed mobile app having to send anything extra when it opens a GRN.
/// A brand-less queue request straight after a GRN was opened is the app's "back" reload (which re-sends the filter it had when the
/// screen was built), so it keeps the remembered filter once; any later brand-less request clears it. Idle for 30 minutes also clears it.
/// </summary>
public sealed class PickerBrandFilterState
{
    private sealed class Entry
    {
        public IReadOnlyList<string> Brands = [];
        public bool GrnOpenedSinceQueue;
        public DateTimeOffset LastUsed;
    }

    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<string, Entry> _byUser = new();
    private readonly Func<DateTimeOffset> _now;

    public PickerBrandFilterState() : this(() => DateTimeOffset.UtcNow) { }

    public PickerBrandFilterState(Func<DateTimeOffset> now) => _now = now;

    /// <summary>A queue request. Returns the brands to apply (empty = every brand).</summary>
    public IReadOnlyList<string> OnQueue(string user, IReadOnlyList<string> requested)
    {
        var now = _now();
        if (requested.Count > 0)
        {
            _byUser[user] = new Entry { Brands = requested, LastUsed = now };
            return requested;
        }

        if (_byUser.TryGetValue(user, out var entry) && now - entry.LastUsed <= Idle && entry.GrnOpenedSinceQueue && entry.Brands.Count > 0)
        {
            entry.GrnOpenedSinceQueue = false;
            entry.LastUsed = now;
            return entry.Brands;
        }

        _byUser.TryRemove(user, out _);
        return [];
    }

    /// <summary>A GRN's detail was requested: returns the brands to narrow its locations to (empty = show all).</summary>
    public IReadOnlyList<string> OnDetail(string user)
    {
        if (!_byUser.TryGetValue(user, out var entry))
        {
            return [];
        }

        var now = _now();
        if (now - entry.LastUsed > Idle)
        {
            _byUser.TryRemove(user, out _);
            return [];
        }

        entry.GrnOpenedSinceQueue = true;
        entry.LastUsed = now;
        return entry.Brands;
    }

    /// <summary>Hides the locations of other brands from a GRN's detail; the totals and variances stay those of the whole GRN.</summary>
    public static InwardDetailDto Narrow(InwardDetailDto detail, IReadOnlyList<string> brands) =>
        brands.Count == 0
            ? detail
            : detail with
            {
                Lines = detail.Lines
                    .Select(l => l.BrandCode != null && brands.Contains(l.BrandCode, StringComparer.OrdinalIgnoreCase) ? l : l with { Putaways = [] })
                    .ToList()
            };
}
