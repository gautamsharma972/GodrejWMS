namespace GodrejWMS.Domain.Entities;

/// <summary>Maps a Brand to a Picker: the brands whose materials appear on that picker's "My List" in the Consolidated Pick-list.
/// A brand can be mapped to several pickers and a picker to several brands. Changing a mapping never touches stock or any order.</summary>
public class BrandPickerAssignment
{
    public string UserId { get; set; } = string.Empty;

    public int BrandId { get; set; }

    public Brand Brand { get; set; } = null!;

    public DateTimeOffset AssignedAt { get; set; }

    public string? AssignedByUserName { get; set; }
}
