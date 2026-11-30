using System.Globalization;
using System.Reflection;
using System.Text;

namespace GodrejWMS.Application.Features.Reports.Core;

/// <summary>Turns any list of report rows into a plain header + text-rows table for a one-sheet Excel export, so every report can be
/// exported without its own column mapping. Columns are the row type's public scalar properties; internal keys (Id, ...Id) and columns
/// that are empty in every row are left out. Dates are shown in India Standard Time, like the screens.</summary>
public static class ReportTableBuilder
{
    private static readonly TimeSpan IndiaOffset = TimeSpan.FromHours(5.5);

    public static (IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows) Build<T>(IEnumerable<T> rows)
    {
        var properties = typeof(T)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && IsScalar(p.PropertyType) && !IsInternalKey(p.Name))
            .ToList();

        var materialised = rows.ToList();
        var table = materialised
            .Select(row => (IReadOnlyList<string>)properties.Select(p => Format(p.GetValue(row))).ToList())
            .ToList();

        // Drop columns that carry nothing in any row (wide DTOs such as ReportRow only fill the columns their report kind uses).
        var keep = Enumerable.Range(0, properties.Count)
            .Where(i => table.Count == 0 || table.Any(r => !IsEmptyValue(r[i])))
            .ToList();

        var headers = keep.Select(i => Humanise(properties[i].Name)).ToList();
        var kept = table.Select(r => (IReadOnlyList<string>)keep.Select(i => r[i]).ToList()).ToList();
        return (headers, kept);
    }

    private static bool IsScalar(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(string) || t.IsPrimitive || t.IsEnum || t == typeof(decimal)
            || t == typeof(DateTimeOffset) || t == typeof(DateTime) || t == typeof(DateOnly) || t == typeof(TimeSpan))
        {
            return true;
        }

        return false;
    }

    private static bool IsInternalKey(string name) => name == "Id" || (name.Length > 2 && name.EndsWith("Id", StringComparison.Ordinal) && char.IsLower(name[^3]));

    private static bool IsEmptyValue(string value) => value.Length == 0 || value == "0";

    private static string Format(object? value) => value switch
    {
        null => "",
        string s => s,
        bool b => b ? "Yes" : "No",
        decimal d => d.ToString("0.###", CultureInfo.InvariantCulture),
        double d => d.ToString("0.##", CultureInfo.InvariantCulture),
        DateTimeOffset o => o.ToOffset(IndiaOffset).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    /// <summary>"MaterialDescription" -> "Material Description"; "GrnNumber" -> "Grn Number".</summary>
    internal static string Humanise(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
            {
                sb.Append(' ');
            }

            sb.Append(name[i]);
        }

        return sb.ToString();
    }
}
