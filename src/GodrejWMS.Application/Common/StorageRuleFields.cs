using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Common;

/// <summary>
/// The storage-rule fields shared by the AOP Description and Material screens and their Excel files: how the storage rule and
/// the highest rack level are shown and read, and how the floor pallet size row is saved.
/// </summary>
public static class StorageRuleFields
{
    public const string RackAndFloorText = "Rack and floor";
    public const string RackOnlyText = "Rack only";
    public const string FloorOnlyText = "Floor only";

    /// <summary>The choices offered for the highest rack level: Ground (-01) to Level 5 (-06).</summary>
    public static IReadOnlyList<int> LevelChoices { get; } = [1, 2, 3, 4, 5, 6];

    public static string ModeText(StorageMode mode) => mode switch
    {
        StorageMode.RackOnly => RackOnlyText,
        StorageMode.FloorOnly => FloorOnlyText,
        _ => RackAndFloorText
    };

    public static string? ModeText(StorageMode? mode) => mode is { } m ? ModeText(m) : null;

    /// <summary>Reads "Rack and floor", "Rack only", "Floor only" (also "rack", "floor", "both"). Blank = not set.</summary>
    public static bool TryParseMode(string? text, out StorageMode? mode)
    {
        mode = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var t = text.Trim().ToLowerInvariant().Replace("&", "and").Replace("  ", " ");
        mode = t switch
        {
            "rack and floor" or "rack + floor" or "both" or "any" or "rackandfloor" => StorageMode.RackAndFloor,
            "rack only" or "rack" or "rackonly" => StorageMode.RackOnly,
            "floor only" or "floor" or "flooronly" => StorageMode.FloorOnly,
            _ => null
        };
        return mode is not null;
    }

    /// <summary>"Ground (-01)", "Level 2 (-03)"; null = no limit.</summary>
    public static string? LevelText(int? level) => level is { } l ? StorageRules.LevelName(l) : null;

    /// <summary>
    /// Reads a highest rack level as shown on screen: "Ground", "Level 2", "Level 2 (-03)", or the location code ending
    /// "-03" / "03" / "3" (all meaning the third level from the floor). Blank = no limit.
    /// </summary>
    public static bool TryParseLevel(string? text, out int? level)
    {
        level = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var t = text.Trim();
        var bracket = t.IndexOf('(');
        if (bracket >= 0 && t.IndexOf(')', bracket) is var close and > 0)
        {
            // "Level 2 (-03)": the code ending is authoritative.
            t = t[(bracket + 1)..close];
        }

        t = t.Trim();
        if (t.Equals("ground", StringComparison.OrdinalIgnoreCase) || t.Equals("g", StringComparison.OrdinalIgnoreCase))
        {
            level = 1;
        }
        else if (t.StartsWith("level", StringComparison.OrdinalIgnoreCase) && int.TryParse(t[5..].Trim(), out var above))
        {
            level = above + 1;
        }
        else if (int.TryParse(t.TrimStart('-'), out var ending))
        {
            level = ending;
        }

        if (level is < 1 or > 20)
        {
            level = null;
        }

        return level is not null;
    }

    /// <summary>
    /// Sets (or clears, when <paramref name="palletCapacityBoxes"/> is null) the pallet size of an AOP Description or a material
    /// for one location type. Exactly one of <paramref name="aopDescriptionId"/> / <paramref name="materialId"/> is given.
    /// The caller saves.
    /// </summary>
    public static async Task SetPalletSizeAsync(
        IApplicationDbContext db,
        int? aopDescriptionId,
        int? materialId,
        int locationTypeId,
        int? palletCapacityBoxes,
        DateTimeOffset now,
        string? userId,
        CancellationToken cancellationToken)
    {
        var row = await db.StoragePalletSizes.FirstOrDefaultAsync(s =>
            s.LocationTypeId == locationTypeId
            && (aopDescriptionId != null ? s.AopDescriptionId == aopDescriptionId : s.MaterialId == materialId), cancellationToken);

        if (palletCapacityBoxes is not { } boxes)
        {
            if (row is not null)
            {
                db.StoragePalletSizes.Remove(row);
            }

            return;
        }

        if (row is null)
        {
            db.StoragePalletSizes.Add(new StoragePalletSize
            {
                AopDescriptionId = aopDescriptionId,
                MaterialId = materialId,
                LocationTypeId = locationTypeId,
                PalletCapacityBoxes = boxes,
                CreatedAt = now,
                CreatedByUserId = userId
            });
        }
        else if (row.PalletCapacityBoxes != boxes)
        {
            row.PalletCapacityBoxes = boxes;
            row.UpdatedAt = now;
            row.UpdatedByUserId = userId;
        }
    }

    /// <summary>Same as <see cref="SetPalletSizeAsync"/> for an entity that isn't saved yet (no id): adds the row through the navigation.</summary>
    public static void AddPalletSize(IApplicationDbContext db, AopDescription? aop, Material? material, int locationTypeId, int boxes, DateTimeOffset now, string? userId) =>
        db.StoragePalletSizes.Add(new StoragePalletSize
        {
            AopDescription = aop,
            Material = material,
            LocationTypeId = locationTypeId,
            PalletCapacityBoxes = boxes,
            CreatedAt = now,
            CreatedByUserId = userId
        });
}
