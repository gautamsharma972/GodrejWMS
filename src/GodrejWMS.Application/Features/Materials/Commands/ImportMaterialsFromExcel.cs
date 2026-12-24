using GodrejWMS.Application.Common.Permissions;
using FluentValidation;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GodrejWMS.Application.Features.Materials.Commands;

/// <summary>Bulk-imports/updates materials from a MaterialMaster-shaped Excel upload.</summary>
[RequiresPermission(PermissionKeys.Masters.Create, PermissionKeys.Masters.Edit)]
public sealed record ImportMaterialsFromExcelCommand(Stream FileStream) : IRequest<ImportMaterialsResult>;

public sealed record ImportMaterialsResult(int Created, int Updated, IReadOnlyList<string> Errors)
{
    public int Skipped { get; init; }
    public IReadOnlyList<string> SkippedRows { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed class ImportMaterialsFromExcelValidator : AbstractValidator<ImportMaterialsFromExcelCommand>
{
    public ImportMaterialsFromExcelValidator()
    {
        RuleFor(x => x.FileStream).NotNull();
    }
}

public sealed class ImportMaterialsFromExcelHandler(
    IApplicationDbContext db,
    IExcelService excel,
    IDateTimeProvider clock,
    ICurrentUserService currentUser,
    IUnitOfWork unitOfWork,
    IOptions<PalletizationOptions> palletization) : IRequestHandler<ImportMaterialsFromExcelCommand, ImportMaterialsResult>
{
    public async Task<ImportMaterialsResult> Handle(ImportMaterialsFromExcelCommand request, CancellationToken cancellationToken)
    {
        if (excel.TryReadSapMaterialMaster(request.FileStream) is { } sapRows)
        {
            return await new SapMaterialImport(db, unitOfWork, clock, currentUser, palletization.Value).RunAsync(sapRows, cancellationToken);
        }

        request.FileStream.Position = 0;
        var rows = excel.ReadMaterialMaster(request.FileStream);
        var errors = new List<string>();
        int created = 0, updated = 0;

        var existing = await db.Materials.ToDictionaryAsync(m => m.MaterialNumber, cancellationToken);
        var activeDesignTypeCodes = await db.DesignTypes
            .Where(d => d.IsActive)
            .Select(d => d.Code)
            .ToListAsync(cancellationToken);
        var activeDesignTypes = activeDesignTypeCodes.ToDictionary(c => c, StringComparer.OrdinalIgnoreCase);
        var activeBrandIds = await db.Brands.Where(x => x.IsActive)
            .ToDictionaryAsync(x => x.Code, x => x.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var activeAopIds = await db.AopDescriptions.Where(x => x.IsActive)
            .ToDictionaryAsync(x => x.Code, x => x.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var movementTypeIdsByCode = await db.SkuMovementTypes
            .ToDictionaryAsync(s => s.Code, s => s.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var floorSizes = await db.StoragePalletSizes
            .Where(s => s.MaterialId != null && s.LocationTypeId == LocationTypeIds.Floor)
            .ToDictionaryAsync(s => s.MaterialId!.Value, cancellationToken);
        var seasonIdsByCode = await db.Seasons
            .ToDictionaryAsync(s => s.Code, s => s.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);

        foreach (var row in rows)
        {
            if (row.MaterialNumber <= 0)
            {
                errors.Add($"Row {row.RowNumber}: Material Number is required.");
                continue;
            }

            if (!activeDesignTypes.TryGetValue(row.DesignType, out var designTypeCode))
            {
                errors.Add($"Row {row.RowNumber}: Design Type '{row.DesignType}' is not active in the Design Type master.");
                continue;
            }

            if (!activeBrandIds.TryGetValue(row.BrandCode, out var brandId))
            {
                errors.Add($"Row {row.RowNumber}: Brand Code '{row.BrandCode}' is not active in the Brand master.");
                continue;
            }

            if (!activeAopIds.TryGetValue(row.AopCode, out var aopDescriptionId))
            {
                errors.Add($"Row {row.RowNumber}: AOP Code '{row.AopCode}' is not active in the AOP Description master.");
                continue;
            }

            if (row.PackSize <= 0)
            {
                errors.Add($"Row {row.RowNumber}: PK Size is required and must be greater than 0.");
                continue;
            }

            if (row.PalletCapacityBoxes <= 0)
            {
                errors.Add($"Row {row.RowNumber}: Pallet Size is required and must be greater than 0.");
                continue;
            }

            // Optional storage columns: absent column = leave unchanged; blank cell = clear the override (use the AOP value).
            StorageMode? storageMode = null;
            int? maxLevel = null;
            int? floorSize = null;
            var storageProblems = new List<string>();
            if (row.StorageRuleText is not null && !StorageRuleFields.TryParseMode(row.StorageRuleText, out storageMode))
                storageProblems.Add($"Storage Rule '{row.StorageRuleText}' is not one of {StorageRuleFields.RackAndFloorText}, {StorageRuleFields.RackOnlyText}, {StorageRuleFields.FloorOnlyText}");
            if (row.HighestRackLevelText is not null && !StorageRuleFields.TryParseLevel(row.HighestRackLevelText, out maxLevel))
                storageProblems.Add($"Highest Rack Level '{row.HighestRackLevelText}' is not Ground, Level 1, Level 2 ... or a code ending like -03");
            if (!string.IsNullOrWhiteSpace(row.FloorPalletSizeText))
            {
                if (decimal.TryParse(row.FloorPalletSizeText, out var n) && n >= 1 && n <= 99999 && n == Math.Floor(n)) floorSize = (int)n;
                else storageProblems.Add($"Floor Pallet Size '{row.FloorPalletSizeText}' must be a whole number of boxes");
            }

            if (storageProblems.Count > 0)
            {
                errors.Add($"Row {row.RowNumber}: {string.Join("; ", storageProblems)}.");
                continue;
            }

            var movementTypeId = movementTypeIdsByCode.GetValueOrDefault(row.MovementTypeCode, SkuMovementTypeIds.SlowMoving);
            var seasonId = seasonIdsByCode.GetValueOrDefault(row.SeasonCode, SeasonIds.Rainy);

            if (existing.TryGetValue(row.MaterialNumber, out var material))
            {
                material.Description = row.Description;
                material.BrandId = brandId;
                material.AopDescriptionId = aopDescriptionId;
                material.DesignType = designTypeCode;
                material.CharacteristicValue = row.CharacteristicValue;
                material.PackSize = row.PackSize;
                material.MrpPrice = row.MrpPrice;
                material.LengthMm = row.LengthMm;
                material.WidthMm = row.WidthMm;
                material.HeightMm = row.HeightMm;
                material.NetWeightKg = row.NetWeightKg;
                material.GrossWeightKg = row.GrossWeightKg;
                material.PalletCapacityBoxes = row.PalletCapacityBoxes;
                material.MovementTypeId = movementTypeId;
                material.SeasonId = seasonId;
                material.RecalculateDerivedFields();
                material.UpdatedAt = clock.UtcNow;
                material.UpdatedByUserId = currentUser.UserId;
                updated++;
            }
            else
            {
                material = new Material
                {
                    MaterialNumber = row.MaterialNumber,
                    Description = row.Description,
                    BrandId = brandId,
                    AopDescriptionId = aopDescriptionId,
                    DesignType = designTypeCode,
                    CharacteristicValue = row.CharacteristicValue,
                    PackSize = row.PackSize,
                    MrpPrice = row.MrpPrice,
                    LengthMm = row.LengthMm,
                    WidthMm = row.WidthMm,
                    HeightMm = row.HeightMm,
                    NetWeightKg = row.NetWeightKg,
                    GrossWeightKg = row.GrossWeightKg,
                    PalletCapacityBoxes = row.PalletCapacityBoxes,
                    MovementTypeId = movementTypeId,
                    SeasonId = seasonId,
                    IsActive = true,
                    CreatedAt = clock.UtcNow,
                    CreatedByUserId = currentUser.UserId
                };
                material.RecalculateDerivedFields();
                db.Materials.Add(material);
                existing[row.MaterialNumber] = material;
                created++;
            }

            if (row.StorageRuleText is not null) material.StorageMode = storageMode;
            if (row.HighestRackLevelText is not null) material.MaxRackLevel = maxLevel;
            if (row.FloorPalletSizeText is not null)
            {
                var current = material.Id != 0 ? floorSizes.GetValueOrDefault(material.Id) : null;
                if (floorSize is { } boxes)
                {
                    if (current is null)
                    {
                        StorageRuleFields.AddPalletSize(db, null, material, LocationTypeIds.Floor, boxes, clock.UtcNow, currentUser.UserId);
                    }
                    else
                    {
                        current.PalletCapacityBoxes = boxes;
                    }
                }
                else if (current is not null)
                {
                    db.StoragePalletSizes.Remove(current);
                    floorSizes.Remove(material.Id);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        return new ImportMaterialsResult(created, updated, errors);
    }
}
