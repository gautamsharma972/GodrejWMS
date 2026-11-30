namespace GodrejWMS.Application.Common;

/// <summary>The age groups of stock, shared by the Aging report and the dashboard. Age is counted in days from the first day of the
/// manufacturing month (PKM); stock with a PKM after today falls in the youngest group.</summary>
public static class InventoryAgeBuckets
{
    public static readonly IReadOnlyList<string> All = ["0-30 days", "31-60 days", "61-90 days", "90+ days"];

    public static string For(int ageDays) => ageDays switch
    {
        <= 30 => All[0],
        <= 60 => All[1],
        <= 90 => All[2],
        _ => All[3]
    };

    public static int SortOrder(string bucket) => bucket switch
    {
        "0-30 days" => 0,
        "31-60 days" => 1,
        "61-90 days" => 2,
        _ => 3
    };
}
