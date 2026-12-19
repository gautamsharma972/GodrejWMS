using GodrejWMS.Domain.Common;

namespace GodrejWMS.Domain.Entities;

public class AopDescription : AuditableEntity
{
    public string Code { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Default storage rule for every material of this AOP Description. Null = racks and floor.</summary>
    public GodrejWMS.Domain.Enums.StorageMode? StorageMode { get; set; }

    /// <summary>Default highest rack level (1 = ground, "-01"). Null = no limit.</summary>
    public int? MaxRackLevel { get; set; }
    public ICollection<Material> Materials { get; set; } = new List<Material>();
    public ICollection<AopDescriptionLocationPreference> LocationPreferences { get; set; } = new List<AopDescriptionLocationPreference>();
}
