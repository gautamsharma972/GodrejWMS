using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.AopDescriptions.Dtos;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.AopDescriptions.Commands;

/// <summary>The AOP Description sheet layout, shared by export, sample format and import so they always match.</summary>
public static class AopDescriptionExcel
{
    public const string Code = "AOP Code";
    public const string Description = "Description";
    public const string StorageRule = "Storage Rule";
    public const string HighestLevel = "Highest Rack Level";
    public const string FloorPalletSize = "Floor Pallet Size";
    public const string Active = "Active";

    public static IReadOnlyList<string> Headers { get; } = [Code, Description, StorageRule, HighestLevel, FloorPalletSize, Active];

    public static ExcelSheet Sheet(IEnumerable<AopDescriptionDto> rows) => new(
        "AOP Descriptions",
        Headers,
        rows.Select(r => (IReadOnlyList<object?>)
        [
            r.Code, r.Description, StorageRuleFields.ModeText(r.StorageMode), StorageRuleFields.LevelText(r.MaxRackLevel),
            r.FloorPalletCapacityBoxes, r.IsActive ? "Yes" : "No"
        ]).ToList());

    /// <summary>A sample with the accepted values, so the customer can fill rules and floor sizes for many AOP codes at once.</summary>
    public static ExcelSheet Sample() => new(
        "AOP Descriptions",
        Headers,
        [
            ["SOAP-100", "Bath soap 100 g", StorageRuleFields.RackAndFloorText, StorageRuleFields.LevelText(3), 60, "Yes"],
            ["HAIR-COL", "Hair colour", StorageRuleFields.FloorOnlyText, null, 45, "Yes"],
            ["AIR-FRESH", "Air freshener", StorageRuleFields.RackOnlyText, StorageRuleFields.LevelText(1), null, "Yes"],
            ["NOTES", $"Storage Rule: {StorageRuleFields.RackAndFloorText} / {StorageRuleFields.RackOnlyText} / {StorageRuleFields.FloorOnlyText}, blank = no rule. " +
                      "Highest Rack Level: Ground, Level 1, Level 2 ... or the code ending (-03), blank = no limit. " +
                      "Floor Pallet Size: boxes per pallet on the floor, blank = Material Master pallet size. Delete this row before uploading.", null, null, null, null]
        ]);
}

public sealed record ImportAopDescriptionsResult(int Created, int Updated, IReadOnlyList<string> Errors);

/// <summary>
/// Creates or updates AOP Descriptions from Excel, matched by AOP Code. Columns other than AOP Code are optional; a column
/// missing from the sheet leaves that field unchanged, while a blank cell in a present column clears it.
/// Rows with errors are skipped and listed; the other rows are saved.
/// </summary>
[RequiresPermission(PermissionKeys.Masters.Create, PermissionKeys.Masters.Edit)]
public sealed record ImportAopDescriptionsFromExcelCommand(Stream File) : IRequest<ImportAopDescriptionsResult>;

public sealed class ImportAopDescriptionsFromExcelHandler(
    IApplicationDbContext db,
    IExcelService excel,
    IDateTimeProvider clock,
    ICurrentUserService currentUser)
    : IRequestHandler<ImportAopDescriptionsFromExcelCommand, ImportAopDescriptionsResult>
{
    public async Task<ImportAopDescriptionsResult> Handle(ImportAopDescriptionsFromExcelCommand request, CancellationToken cancellationToken)
    {
        var rows = excel.ReadTable(request.File, AopDescriptionExcel.Code);
        var existing = await db.AopDescriptions.ToDictionaryAsync(a => a.Code, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var floorSizes = await db.StoragePalletSizes
            .Where(s => s.AopDescriptionId != null && s.LocationTypeId == LocationTypeIds.Floor)
            .ToDictionaryAsync(s => s.AopDescriptionId!.Value, cancellationToken);

        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int created = 0, updated = 0;
        var now = clock.UtcNow;

        foreach (var row in rows)
        {
            var code = row.Get(AopDescriptionExcel.Code);
            if (code is null || code.Equals("NOTES", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var problems = new List<string>();
            if (code.Length > 50) problems.Add("AOP Code is longer than 50 characters");
            if (!seen.Add(code)) problems.Add("AOP Code appears more than once in the file");

            var description = row.Get(AopDescriptionExcel.Description);
            if (description?.Length > 200) problems.Add("Description is longer than 200 characters");

            StorageMode? mode = null;
            if (row.Has(AopDescriptionExcel.StorageRule) && !StorageRuleFields.TryParseMode(row.Get(AopDescriptionExcel.StorageRule), out mode))
                problems.Add($"Storage Rule '{row.Get(AopDescriptionExcel.StorageRule)}' is not one of {StorageRuleFields.RackAndFloorText}, {StorageRuleFields.RackOnlyText}, {StorageRuleFields.FloorOnlyText}");

            int? level = null;
            if (row.Has(AopDescriptionExcel.HighestLevel) && !StorageRuleFields.TryParseLevel(row.Get(AopDescriptionExcel.HighestLevel), out level))
                problems.Add($"Highest Rack Level '{row.Get(AopDescriptionExcel.HighestLevel)}' is not Ground, Level 1, Level 2 ... or a code ending like -03");

            int? floorSize = null;
            var floorText = row.Get(AopDescriptionExcel.FloorPalletSize);
            if (floorText is not null)
            {
                if (decimal.TryParse(floorText, out var n) && n >= 1 && n <= 99999 && n == Math.Floor(n)) floorSize = (int)n;
                else problems.Add($"Floor Pallet Size '{floorText}' must be a whole number of boxes");
            }

            bool? active = null;
            var activeText = row.Get(AopDescriptionExcel.Active);
            if (activeText is not null)
            {
                active = activeText.ToLowerInvariant() switch
                {
                    "yes" or "y" or "true" or "1" or "active" => true,
                    "no" or "n" or "false" or "0" or "inactive" => false,
                    _ => null
                };
                if (active is null) problems.Add($"Active '{activeText}' must be Yes or No");
            }

            if (problems.Count > 0)
            {
                errors.Add($"Row {row.RowNumber} ({code}): {string.Join("; ", problems)}.");
                continue;
            }

            if (!existing.TryGetValue(code, out var aop))
            {
                aop = new AopDescription { Code = code, IsActive = true, CreatedAt = now, CreatedByUserId = currentUser.UserId };
                db.AopDescriptions.Add(aop);
                existing[code] = aop;
                created++;
            }
            else
            {
                aop.UpdatedAt = now;
                aop.UpdatedByUserId = currentUser.UserId;
                updated++;
            }

            if (row.Has(AopDescriptionExcel.Description)) aop.Description = description;
            if (row.Has(AopDescriptionExcel.StorageRule)) aop.StorageMode = mode;
            if (row.Has(AopDescriptionExcel.HighestLevel)) aop.MaxRackLevel = level;
            if (active is { } isActive) aop.IsActive = isActive;

            if (row.Has(AopDescriptionExcel.FloorPalletSize))
            {
                var current = aop.Id != 0 ? floorSizes.GetValueOrDefault(aop.Id) : null;
                if (floorSize is { } boxes)
                {
                    if (current is null)
                    {
                        StorageRuleFields.AddPalletSize(db, aop, null, LocationTypeIds.Floor, boxes, now, currentUser.UserId);
                    }
                    else if (current.PalletCapacityBoxes != boxes)
                    {
                        current.PalletCapacityBoxes = boxes;
                        current.UpdatedAt = now;
                        current.UpdatedByUserId = currentUser.UserId;
                    }
                }
                else if (current is not null)
                {
                    db.StoragePalletSizes.Remove(current);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new ImportAopDescriptionsResult(created, updated, errors);
    }
}
