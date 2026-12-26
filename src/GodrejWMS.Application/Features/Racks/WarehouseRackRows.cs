using System.Text.RegularExpressions;

namespace GodrejWMS.Application.Features.Racks;

/// <summary>
/// The order the racks are drawn in across the warehouse, shared by the Warehouse Heatmap (2D) and the Warehouse 3D view so both
/// always place the racks the same way. One row per Map row when racks are placed on the map; otherwise one row per rack name
/// (rack name A = codes A, A1; B = B, B1, B2 ...). Rows run from the north (the last rack name, Q) to the south (A), so rack A sits
/// right after F-01 at the bottom. Within a row the racks run by Map order, then by code in natural order (B, B1, B2 ... B10).
/// </summary>
public static class WarehouseRackRows
{
    public static List<List<T>> Order<T>(
        IEnumerable<T> racks, Func<T, string> code, Func<T, string> name, Func<T, int?> mapRow, Func<T, int?> mapOrder)
    {
        var list = racks.ToList();
        // Placed racks keep the order they come in (callers pass them by Map row, Map order, then code).
        var placed = list.Where(r => mapRow(r) is not null).GroupBy(r => mapRow(r)!.Value).OrderByDescending(g => g.Key)
            .Select(g => g.ToList());
        var unplaced = list.Where(r => mapRow(r) is null)
            .GroupBy(r => name(r).Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Key, NaturalOrder.Instance)
            .Select(g => g.OrderBy(r => mapOrder(r) ?? int.MaxValue).ThenBy(code, NaturalOrder.Instance).ToList());
        return placed.Concat(unplaced).ToList();
    }
}

/// <summary>Orders text with its numbers by value: B, B1, B2 ... B10 (not B1, B10, B2).</summary>
public sealed class NaturalOrder : IComparer<string>
{
    public static readonly NaturalOrder Instance = new();

    public int Compare(string? x, string? y)
    {
        var a = Regex.Split(x ?? "", "([0-9]+)");
        var b = Regex.Split(y ?? "", "([0-9]+)");
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var result = long.TryParse(a[i], out var na) && long.TryParse(b[i], out var nb)
                ? na.CompareTo(nb)
                : string.Compare(a[i], b[i], StringComparison.OrdinalIgnoreCase);
            if (result != 0)
            {
                return result;
            }
        }

        return a.Length.CompareTo(b.Length);
    }
}
