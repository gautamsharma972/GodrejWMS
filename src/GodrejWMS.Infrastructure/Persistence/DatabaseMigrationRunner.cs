using GodrejWMS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GodrejWMS.Infrastructure.Persistence;

/// <summary>
/// Applies pending EF Core migrations only. Application/demo/reference-data seeders are
/// intentionally not part of the production startup path.
/// </summary>
public static class DatabaseMigrationRunner
{
    public static async Task ApplyPendingAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var logger = scope.ServiceProvider
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(nameof(DatabaseMigrationRunner));

        var pendingMigrations = (await db.Database.GetPendingMigrationsAsync()).ToArray();
        if (pendingMigrations.Length == 0)
        {
            logger.LogInformation("Database schema is current; no pending migrations were found.");
        }
        else
        {
            logger.LogInformation(
                "Applying {MigrationCount} pending database schema migration(s): {Migrations}",
                pendingMigrations.Length,
                string.Join(", ", pendingMigrations));

            await db.Database.MigrateAsync();
        }

        await EnsureSystemZoneTypesAsync(db, logger);
        await EnsureSystemLocationTypesAsync(db, logger);
    }

    /// <summary>
    /// The location types the application knows by id: the original four and the ones added with FLOOR support. Like the
    /// system zone types these are reference rows, not sample data: idempotent, only a missing row is added (looked up by
    /// id and by code, so a type an admin already created under the same code is kept). New types start with automatic
    /// put-away off. Afterwards the virtual (overflow) and GIT locations, which were created as Floor, are moved to the
    /// Virtual type so they are never mistaken for real floor locations.
    /// </summary>
    private static async Task EnsureSystemLocationTypesAsync(AppDbContext db, ILogger logger)
    {
        var required = new (int Id, string Code, string Name, string Description, int SortOrder, bool Mixed, bool Pkm, bool Auto, int? Pallets)[]
        {
            (LocationTypeIds.Rack, LocationTypeCodes.Rack, "Rack", "Racked pallet positions, one material per location", 10, false, true, true, null),
            (LocationTypeIds.Pallet, LocationTypeCodes.Pallet, "Pallet", "Pallet positions", 20, false, true, false, null),
            (LocationTypeIds.Floor, LocationTypeCodes.Floor, "Floor", "Floor locations holding several pallets, which may be different materials", 30, true, true, false, 3),
            (LocationTypeIds.Yard, LocationTypeCodes.Yard, "Yard", "Open yard", 40, false, true, false, null),
            (LocationTypeIds.Bin, LocationTypeCodes.Bin, "Bin", "Small-parts bins", 50, false, false, false, null),
            (LocationTypeIds.Bulk, LocationTypeCodes.Bulk, "Bulk", "Bulk storage blocks", 60, true, true, false, null),
            (LocationTypeIds.Cage, LocationTypeCodes.Cage, "Cage", "Secured cage for high-value stock", 70, true, true, false, null),   // mixed materials and PKMs; never auto put-away
            (LocationTypeIds.Dock, LocationTypeCodes.Dock, "Dock", "Loading and unloading docks", 80, true, true, false, null),
            (LocationTypeIds.Qc, LocationTypeCodes.Qc, "QC", "Quality-check area", 90, true, true, false, null),
            (LocationTypeIds.Shelf, LocationTypeCodes.Shelf, "Shelf", "Shelving", 100, false, false, false, null),
            (LocationTypeIds.Staging, LocationTypeCodes.Staging, "Staging", "Staging lanes before dispatch or put-away", 110, true, true, false, null),
            (LocationTypeIds.Storage, LocationTypeCodes.Storage, "Storage", "General storage", 120, false, false, false, null),
            (LocationTypeIds.Virtual, LocationTypeCodes.Virtual, "Virtual", "System overflow and GIT locations; not created by hand", 130, false, true, true, null)
        };

        foreach (var type in required)
        {
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO LocationTypes (Id, Code, DisplayName, Description, SortOrder, IsActive, AllowMixedMaterials, AllowPkmMixing, AutoPutaway, DefaultMaxPallets, CreatedAt)
                SELECT {type.Id}, {type.Code}, {type.Name}, {type.Description}, {type.SortOrder}, 1, {type.Mixed}, {type.Pkm}, {type.Auto}, {type.Pallets}, UTC_TIMESTAMP(6)
                FROM DUAL
                WHERE NOT EXISTS (SELECT 1 FROM LocationTypes WHERE Id = {type.Id})
                  AND NOT EXISTS (SELECT 1 FROM LocationTypes WHERE Code = {type.Code})");
            if (inserted > 0)
            {
                logger.LogInformation("Location type '{Code}' (id {Id}) was missing and has been created.", type.Code, type.Id);
            }
            else if (!await db.LocationTypes.AsNoTracking().AnyAsync(t => t.Id == type.Id))
            {
                logger.LogError(
                    "A location type with code '{Code}' exists under a different id than the expected {Id}; features that need it will fail until it is corrected.",
                    type.Code, type.Id);
            }
        }

        if (await db.LocationTypes.AsNoTracking().AnyAsync(t => t.Id == LocationTypeIds.Virtual))
        {
            var moved = await db.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE PalletPositions SET LocationType = {LocationTypeIds.Virtual}
                WHERE LocationType <> {LocationTypeIds.Virtual} AND (IsVirtual = 1 OR ZoneType = {ZoneTypeIds.Git})");
            if (moved > 0)
            {
                logger.LogInformation("{Count} virtual / GIT location(s) moved to the Virtual location type.", moved);
            }
        }
    }

    /// <summary>
    /// The Overflow (virtual locations) and GIT (picker set-aside) zone types are system rows the application itself needs: a
    /// location cannot be created in a zone that does not exist. They used to be inserted only by migration SQL compiled in under
    /// INCLUDE_MIGRATION_SEED_DATA, which no build defines, so a database built from the migrations alone never got them and
    /// "set aside as GIT" failed on a foreign key. This is not sample data: it is idempotent and runs on every start, only
    /// adding a row that is missing.
    /// </summary>
    private static async Task EnsureSystemZoneTypesAsync(AppDbContext db, ILogger logger)
    {
        var required = new (int Id, string Code, string Name, string Description, int SortOrder)[]
        {
            (ZoneTypeIds.Overflow, ZoneTypeCodes.Overflow, "Overflow", "Auto-generated virtual overflow locations", 90),
            (ZoneTypeIds.Git, ZoneTypeCodes.Git, "GIT", "Picker set-aside stock, not yet racked", 91)
        };

        foreach (var zone in required)
        {
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO ZoneTypes (Id, Code, DisplayName, Description, SortOrder, IsActive, CreatedAt)
                SELECT {zone.Id}, {zone.Code}, {zone.Name}, {zone.Description}, {zone.SortOrder}, 1, UTC_TIMESTAMP(6)
                FROM DUAL
                WHERE NOT EXISTS (SELECT 1 FROM ZoneTypes WHERE Id = {zone.Id})
                  AND NOT EXISTS (SELECT 1 FROM ZoneTypes WHERE Code = {zone.Code})");
            if (inserted > 0)
            {
                logger.LogWarning("System zone type '{Code}' (id {Id}) was missing and has been created.", zone.Code, zone.Id);
            }
            else if (!await db.ZoneTypes.AsNoTracking().AnyAsync(z => z.Id == zone.Id))
            {
                logger.LogError(
                    "A zone type with code '{Code}' exists under a different id than the expected {Id}; features that need it will fail until it is corrected.",
                    zone.Code, zone.Id);
            }
        }
    }
}
