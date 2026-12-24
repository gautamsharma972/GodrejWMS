using System.Globalization;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Materials.Dtos;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Materials.Commands;

/// <summary>
/// Loads the SAP-style material sheet. A material code already in the master only gets its Stack Norm set.
/// A blank or 0 Stack Norm counts as the default one. A new code is created
/// with a pallet size worked out from the box size and the Stack Norm. Everything is saved in one transaction.
/// </summary>
internal sealed class SapMaterialImport(
    IApplicationDbContext db,
    IUnitOfWork unitOfWork,
    IDateTimeProvider clock,
    ICurrentUserService currentUser,
    PalletizationOptions settings)
{
    private const int BatchSize = 1000;
    private const string AllSeasonCode = "All";

    // Compares codes the way the database's unique indexes do: case and accents do not count.
    private static readonly StringComparer CodeComparer =
        StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

    private sealed record Addition(SapMaterialRow Row, string Characteristics, string DesignType, string BrandCode, int? AopId, string NewAopCode, int StackNorm);

    public Task<ImportMaterialsResult> RunAsync(IReadOnlyList<SapMaterialRow> rows, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(ct => LoadAsync(rows, ct), cancellationToken);

    private async Task<ImportMaterialsResult> LoadAsync(IReadOnlyList<SapMaterialRow> rows, CancellationToken cancellationToken)
    {
        var skipped = new List<string>();
        var usable = new List<SapMaterialRow>();
        foreach (var row in rows)
        {
            if (row.Description.Contains("DO NOT USE", StringComparison.OrdinalIgnoreCase) || row.Description.Contains("BLOCKED", StringComparison.OrdinalIgnoreCase))
                skipped.Add($"Row {row.RowNumber}: {row.MaterialNumberText} {row.Description} (marked DO NOT USE / BLOCKED).");
            else
                usable.Add(row);
        }

        // The whole sheet is checked before anything is saved: on any error every problem is listed with its row number and
        // nothing is created or changed.
        var errors = new List<string>();
        foreach (var row in usable)
        {
            if (row.MaterialNumber <= 0)
                errors.Add($"Row {row.RowNumber}: Material Number '{row.MaterialNumberText}' has no material code in its last 8 characters.");
            if (string.IsNullOrWhiteSpace(row.Description))
                errors.Add($"Row {row.RowNumber}: Material {row.MaterialNumberText} has no Description.");
        }

        // The master keys materials by the last 8 digits: two different full numbers with the same last 8 digits cannot both be loaded.
        foreach (var clash in usable.Where(r => r.MaterialNumber > 0).GroupBy(r => r.MaterialNumber))
        {
            var fullNumbers = clash.GroupBy(r => NormalizeFull(r.MaterialNumberText)).ToList();
            if (fullNumbers.Count > 1)
            {
                errors.Add($"Material numbers {string.Join(" and ", fullNumbers.Select(g => $"{g.First().MaterialNumberText} (row {string.Join(", ", g.Select(r => r.RowNumber))})"))} " +
                           $"are different but share the last 8 digits {clash.Key:D8}. Correct the sheet so each material code is unique.");
            }
        }

        if (errors.Count > 0)
        {
            return new ImportMaterialsResult(0, 0, errors)
            {
                Skipped = skipped.Count,
                SkippedRows = skipped
            };
        }

        var existingIds = await db.Materials.AsNoTracking()
            .Select(m => new { m.MaterialNumber, m.Id })
            .ToDictionaryAsync(m => m.MaterialNumber, m => m.Id, cancellationToken);

        var allAops = await db.AopDescriptions.AsNoTracking()
            .Select(a => new { a.Id, a.Code, a.Description, a.IsActive }).ToListAsync(cancellationToken);
        var aopRows = allAops.Where(a => a.IsActive).ToList();
        var aopIds = new Dictionary<string, int>(CodeComparer);
        foreach (var a in aopRows) aopIds.TryAdd(a.Code.Trim(), a.Id);
        foreach (var a in aopRows)
        {
            if (!string.IsNullOrWhiteSpace(a.Description)) aopIds.TryAdd(a.Description.Trim(), a.Id);
        }

        // An inactive code is still in the master (it cannot be added twice), but materials are not linked to it.
        var inactiveAops = allAops.Where(a => !a.IsActive).Select(a => a.Code.Trim()).ToHashSet(CodeComparer);

        var brandIds = new Dictionary<string, int>(CodeComparer);
        foreach (var b in await db.Brands.AsNoTracking().Select(b => new { b.Id, b.Code }).ToListAsync(cancellationToken))
            brandIds.TryAdd(b.Code.Trim(), b.Id);
        var designTypes = new Dictionary<string, string>(CodeComparer);
        foreach (var code in await db.DesignTypes.AsNoTracking().Select(d => d.Code).ToListAsync(cancellationToken))
            designTypes.TryAdd(code.Trim(), code);

        var seasonId = await db.Seasons.AsNoTracking().Where(s => s.Code == AllSeasonCode).Select(s => (int?)s.Id).FirstOrDefaultAsync(cancellationToken);

        var now = clock.UtcNow;
        var userId = currentUser.UserId;
        var inactiveAop = new Dictionary<string, List<long>>(CodeComparer);
        var notes = new Dictionary<string, List<long>>();
        static void Note(Dictionary<string, List<long>> into, string key, long number)
        {
            if (!into.TryGetValue(key, out var list)) into[key] = list = [];
            list.Add(number);
        }

        string Cut(string value, int length, string field, long number)
        {
            if (value.Length <= length) return value;
            Note(notes, $"{field} was longer than {length} characters and was cut", number);
            return value[..length].TrimEnd();
        }

        // One entry per material code, and the Brand / Design Type / AOP master entries the new ones need.
        var updates = new List<(int Id, int StackNorm)>();
        var additions = new List<Addition>();
        var newBrands = new Dictionary<string, Brand>(CodeComparer);
        var newDesignTypes = new Dictionary<string, DesignType>(CodeComparer);
        var newAops = new Dictionary<string, AopDescription>(CodeComparer);
        foreach (var group in usable.GroupBy(r => r.MaterialNumber))
        {
            var row = group.First();
            var number = group.Key;
            var norms = group.Select(r => r.StackNorm).Where(n => n > 0).Distinct().ToList();
            var stackNorm = norms.Count > 0 ? norms[0] : 0;
            if (norms.Count > 1) Note(notes, "Rows of one material give different Stack Norms; the first one was used", number);

            if (stackNorm == 0)
            {
                stackNorm = settings.DefaultStackNorm;
                Note(notes, $"Stack Norm blank or 0; {stackNorm} used", number);
            }

            if (existingIds.TryGetValue(number, out var id))
            {
                updates.Add((id, stackNorm));
                continue;
            }

            var values = group.Select(r => r.CharacteristicValue).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var characteristics = Cut(string.Join(", ", values), 1000, "Characteristic Value", number);
            var designType = string.Empty;
            if (values.Count == 0)
            {
                Note(notes, "No Characteristic Value, so no Design Type", number);
            }
            else
            {
                var code = Cut(values[0], 20, "Design Type", number);
                if (!designTypes.TryGetValue(code, out var known))
                {
                    newDesignTypes.Add(code, new DesignType { Code = code, IsActive = true, CreatedAt = now, CreatedByUserId = userId });
                    designTypes.Add(code, code);
                    known = code;
                }

                designType = known;
            }

            var brandCode = Cut(row.BrandCode, 50, "Brand Code", number);
            if (brandCode.Length == 0) Note(notes, "No Mother Brand, so no Brand Code", number);
            else if (!brandIds.ContainsKey(brandCode))
                newBrands.TryAdd(brandCode, new Brand { Code = brandCode, IsActive = true, CreatedAt = now, CreatedByUserId = userId });

            int? aopId = null;
            var aopCode = string.Empty;
            if (row.AopText.Length == 0) Note(notes, "No AOP Track Code Description, so the default Storage Rule applies", number);
            else if (aopIds.TryGetValue(row.AopText, out var found)) aopId = found;
            else
            {
                var code = Cut(row.AopText, 50, "AOP Code", number);
                if (aopIds.TryGetValue(code, out found)) aopId = found;
                else if (inactiveAops.Contains(code)) Note(inactiveAop, code, number);
                else
                {
                    aopCode = code;
                    // Storage Rule, highest rack level and floor pallet size stay empty, for the user to set later.
                    newAops.TryAdd(code, new AopDescription
                    {
                        Code = code,
                        Description = row.AopText.Length > 200 ? row.AopText[..200].TrimEnd() : row.AopText,
                        IsActive = true,
                        CreatedAt = now,
                        CreatedByUserId = userId
                    });
                }
            }

            if (row.PackSize <= 0) Note(notes, "Each (pack size) is blank or 0; loaded as 1", number);
            additions.Add(new Addition(row, characteristics, designType, brandCode, aopId, aopCode, stackNorm));
        }

        if (additions.Count > 0 && seasonId is null)
        {
            throw new InvalidOperationException($"New materials are loaded with Season '{AllSeasonCode}'. Add a season with that code in the Season master and upload again.");
        }

        var warnings = new List<string>();
        var newAopIds = new Dictionary<string, int>(CodeComparer);
        if (newBrands.Count > 0 || newDesignTypes.Count > 0 || newAops.Count > 0)
        {
            db.Brands.AddRange(newBrands.Values);
            db.DesignTypes.AddRange(newDesignTypes.Values);
            db.AopDescriptions.AddRange(newAops.Values);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var (code, brand) in newBrands) brandIds[code] = brand.Id;
            foreach (var (code, aop) in newAops) newAopIds[code] = aop.Id;
            if (newAops.Count > 0) warnings.Add($"{newAops.Count} new AOP Code(s) added to the AOP Master: {string.Join(", ", newAops.Keys)}.");
            if (newBrands.Count > 0) warnings.Add($"{newBrands.Count} new Brand Code(s) added to the Brand master: {Some(newBrands.Keys)}.");
            if (newDesignTypes.Count > 0) warnings.Add($"{newDesignTypes.Count} new Design Type(s) added to the Design Type master: {Some(newDesignTypes.Keys)}.");
        }

        foreach (var batch in updates.Chunk(BatchSize))
        {
            db.ChangeTracker.Clear();
            var ids = batch.Select(u => u.Id).ToList();
            var tracked = await db.Materials.Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, cancellationToken);
            foreach (var (id, stackNorm) in batch)
            {
                var material = tracked[id];
                if (material.StackNorm == stackNorm) continue;
                material.StackNorm = stackNorm;
                material.UpdatedAt = now;
                material.UpdatedByUserId = userId;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        foreach (var batch in additions.Chunk(BatchSize))
        {
            db.ChangeTracker.Clear();
            foreach (var (row, characteristics, designType, brandCode, aopId, newAopCode, stackNorm) in batch)
            {
                var perLayer = PalletizationCalculator.BoxesPerLayer(settings.PalletLengthMm, settings.PalletWidthMm, row.LengthMm, row.WidthMm);
                var palletSize = perLayer * PalletizationCalculator.RackLayers(stackNorm, row.HeightMm, settings.RackStackHeightMm);
                if (palletSize <= 0)
                {
                    palletSize = settings.FallbackPalletSizeBoxes;
                    var reason = row.LengthMm <= 0 || row.WidthMm <= 0 || row.HeightMm <= 0 ? "a box dimension is 0"
                        : perLayer == 0 ? "the box is larger than the pallet"
                        : "the box is taller than the rack stack height";
                    Note(notes, $"Pallet Size {settings.FallbackPalletSizeBoxes} used because {reason}", row.MaterialNumber);
                }

                var material = new Material
                {
                    MaterialNumber = row.MaterialNumber,
                    Description = Cut(row.Description, 200, "Description", row.MaterialNumber),
                    BrandId = brandCode.Length == 0 ? null : brandIds[brandCode],
                    AopDescriptionId = newAopCode.Length == 0 ? aopId : newAopIds[newAopCode],
                    DesignType = designType,
                    CharacteristicValue = characteristics.Length == 0 ? null : characteristics,
                    PackSize = Math.Max(1, row.PackSize),
                    MrpPrice = row.MrpPrice,
                    LengthMm = row.LengthMm,
                    WidthMm = row.WidthMm,
                    HeightMm = row.HeightMm,
                    NetWeightKg = row.NetWeightKg,
                    GrossWeightKg = row.GrossWeightKg,
                    PalletCapacityBoxes = palletSize,
                    StackNorm = stackNorm,
                    MovementTypeId = SkuMovementTypeIds.FastMoving,
                    SeasonId = seasonId!.Value,
                    IsActive = true,
                    CreatedAt = now,
                    CreatedByUserId = userId
                };
                material.RecalculateDerivedFields();
                db.Materials.Add(material);

                // Floor pallet: the full Stack Norm, with no height limit.
                if (perLayer > 0 && stackNorm > 0)
                {
                    StorageRuleFields.AddPalletSize(db, null, material, LocationTypeIds.Floor, perLayer * stackNorm, now, userId);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();

        foreach (var (aop, numbers) in inactiveAop.OrderByDescending(x => x.Value.Count))
            warnings.Add($"AOP '{aop}' is inactive in the AOP Master: {numbers.Count} material(s) loaded with the default Storage Rule ({Some(numbers)}).");
        foreach (var (reason, numbers) in notes)
            warnings.Add($"{reason}: {numbers.Count} material(s) ({Some(numbers)}).");

        return new ImportMaterialsResult(additions.Count, updates.Count, [])
        {
            Skipped = skipped.Count,
            SkippedRows = skipped,
            Warnings = warnings
        };
    }

    /// <summary>The full material number as written, without spaces and leading zeros (so "000123" and "123" are the same number).</summary>
    private static string NormalizeFull(string text)
    {
        var compact = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        var trimmed = compact.TrimStart('0');
        return trimmed.Length == 0 ? "0" : trimmed;
    }

    private static string Some<T>(IEnumerable<T> items)
    {
        var list = items.ToList();
        return string.Join(", ", list.Take(10)) + (list.Count > 10 ? $" and {list.Count - 10} more" : string.Empty);
    }
}
