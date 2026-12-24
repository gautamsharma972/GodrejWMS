using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Materials.Dtos;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Materials.Queries;

public sealed record GetMaterialByIdQuery(int Id) : IRequest<MaterialDto>;

public sealed class GetMaterialByIdHandler(IApplicationDbContext db) : IRequestHandler<GetMaterialByIdQuery, MaterialDto>
{
    public async Task<MaterialDto> Handle(GetMaterialByIdQuery request, CancellationToken cancellationToken)
    {
        var m = await db.Materials.AsNoTracking().Include(x => x.Brand).Include(x => x.AopDescription).Include(x => x.MovementType).Include(x => x.Season).Include(x => x.PreferredZoneType).FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
            ?? throw new NotFoundException(nameof(Material), request.Id);

        var sizes = (await db.StoragePalletSizes.AsNoTracking()
                // AOP rows only when the material has an AOP Code: comparing with a null AOP id would load every material-level row.
                .Where(s => s.LocationTypeId == LocationTypeIds.Floor
                    && (s.MaterialId == m.Id || (m.AopDescriptionId != null && s.AopDescriptionId == m.AopDescriptionId)))
                .Select(s => new { s.MaterialId, s.AopDescriptionId, s.PalletCapacityBoxes })
                .ToListAsync(cancellationToken))
            .ToDictionary(s => (s.MaterialId ?? s.AopDescriptionId ?? 0, s.MaterialId != null), s => (int?)s.PalletCapacityBoxes);

        return new MaterialDto(
            m.Id, m.MaterialNumber, m.Description,
            m.BrandId, m.Brand?.Code, m.Brand?.Description,
            m.AopDescriptionId, m.AopDescription?.Code, m.AopDescription?.Description,
            m.DesignType, m.CharacteristicValue,
            m.PackSize, m.MrpPrice, m.LengthMm, m.WidthMm, m.HeightMm, m.VolumeMm3,
            m.NetWeightKg, m.GrossWeightKg, m.BoxWeightKg, m.PalletCapacityBoxes,
            m.PalletWeightKg, m.MovementTypeId, m.MovementType.Code, m.MovementType.DisplayName,
            m.SeasonId, m.Season.Code, m.Season.DisplayName,
            m.PreferredZoneTypeId, m.PreferredZoneType?.DisplayName, m.RequirePreferredZone, m.IsActive,
            m.StorageMode, m.MaxRackLevel, sizes.GetValueOrDefault((m.Id, true)),
            m.AopDescription?.StorageMode, m.AopDescription?.MaxRackLevel, sizes.GetValueOrDefault((m.AopDescriptionId ?? 0, false)), m.StackNorm);
    }
}
