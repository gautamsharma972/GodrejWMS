namespace GodrejWMS.Application.Features.LocationTypes.Dtos;

public sealed record LocationTypeDto(
    int Id,
    string Code,
    string DisplayName,
    string? Description,
    int SortOrder,
    bool IsActive,
    bool AllowMixedMaterials = false,
    bool AllowPkmMixing = true,
    bool AutoPutaway = false,
    int? DefaultMaxPallets = null,
    int LocationCount = 0)
{
    /// <summary>The Virtual type is managed by the system (overflow and GIT locations); its switches can't be changed.</summary>
    public bool IsSystem => Id == GodrejWMS.Domain.Entities.LocationTypeIds.Virtual;
}
