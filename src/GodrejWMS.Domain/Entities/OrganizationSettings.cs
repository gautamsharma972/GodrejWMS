namespace GodrejWMS.Domain.Entities;

/// <summary>Vendor-configurable, org-wide settings for this single-tenant deployment - a
/// deliberate singleton row (always Id = 1), edited only from the hidden Platform Admin screen.
/// Null limits mean unlimited - the seeded default, so an existing deployment's behavior never
/// changes until a Platform Admin explicitly sets one.</summary>
public class OrganizationSettings
{
    public int Id { get; set; }

    public int? MaxUsers { get; set; }

    public int? MaxWarehouses { get; set; }

    /// <summary>Whether the Productivity analysis feature exists for this organization. Off by default;
    /// only a Platform Admin turns it on. While off it is unavailable to everyone, whatever the
    /// role-permission matrix says; the stored role grants are kept so switching it back on restores them.</summary>
    public bool ProductivityAnalysisEnabled { get; set; }
}
