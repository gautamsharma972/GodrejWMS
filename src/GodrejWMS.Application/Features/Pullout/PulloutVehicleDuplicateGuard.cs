using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout;

/// <summary>The same vehicle going to the same destination twice on one Indian Standard Time day is the same order seen again
/// (a pending order counts; a rejected one does not). Used by the single-sheet Excel, the paste and the multi-sheet workbook uploads. Manual entries are not checked.</summary>
public static class PulloutVehicleDuplicateGuard
{
    public static async Task EnsureNotDuplicateAsync(
        IApplicationDbContext db, IDateTimeProvider clock, string? vehicleNumber, IEnumerable<string?> destinations, CancellationToken cancellationToken)
    {
        var existing = await FindAsync(db, clock, vehicleNumber, destinations, cancellationToken);
        if (existing is not null)
        {
            throw new InvalidOperationException(
                $"Duplicate entry: vehicle {vehicleNumber!.Trim()} already has a pull-out to {existing.Value.Destination} today ({existing.Value.ReferenceNumber}). " +
                $"Reject {existing.Value.ReferenceNumber} first if this one must be uploaded.");
        }
    }

    /// <summary>Today's (IST) non-rejected pull-out for the same vehicle and one of the destinations, or null. The multi-sheet workbook
    /// uses this to skip a sheet instead of failing the whole upload.</summary>
    public static async Task<(string ReferenceNumber, string Destination)?> FindAsync(
        IApplicationDbContext db, IDateTimeProvider clock, string? vehicleNumber, IEnumerable<string?> destinations, CancellationToken cancellationToken)
    {
        var vehicle = vehicleNumber?.Trim();
        var plants = destinations.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (string.IsNullOrEmpty(vehicle) || plants.Count == 0)
        {
            return null;
        }

        var (start, end) = IstDay.RangeUtc(clock.UtcNow);
        // Today's orders are few: compared here so "MH 12 AB 1234" and "mh12ab1234" are the same vehicle and destinations ignore case.
        var key = Normalize(vehicle);
        var today = await db.PulloutTransactions.AsNoTracking()
            .Where(t => !t.IsRejected && t.CreatedAt >= start && t.CreatedAt < end && t.VehicleNumber != null)
            .Select(t => new { t.ReferenceNumber, t.CreatedAt, t.VehicleNumber, Plants = t.Lines.Where(l => l.PlantName != null).Select(l => l.PlantName!).ToList() })
            .ToListAsync(cancellationToken);
        var existing = today
            .Where(t => Normalize(t.VehicleNumber!) == key)
            .Select(t => new { t.ReferenceNumber, t.CreatedAt, Plant = t.Plants.FirstOrDefault(p => plants.Contains(p.Trim(), StringComparer.OrdinalIgnoreCase)) })
            .Where(t => t.Plant is not null)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefault();
        return existing is null ? null : (existing.ReferenceNumber, existing.Plant!);
    }

    private static string Normalize(string vehicle) =>
        new string(vehicle.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();
}
