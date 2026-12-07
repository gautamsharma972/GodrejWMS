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

    /// <summary>Whether the AI Chat (answers, tables, charts, exports, drafts) exists for this organization (a separately priced feature). Off by default;
    /// only a Platform Admin turns it on. While off it is unavailable to everyone; role grants are kept.</summary>
    public bool AiChatEnabled { get; set; }

    /// <summary>Whether the AI Chat may also run uploads for the user (inward, material and pullout Excel files, with a
    /// preview and a Confirm step). A further, separately priced feature; needs <see cref="AiChatEnabled"/> too.</summary>
    public bool AiImportsEnabled { get; set; }

    /// <summary>Kinds of change Ask Nexa may NOT make for this organization (comma separated keys, e.g. "inventory,cycle_count").
    /// Empty = every kind is allowed. Set only by a Platform Admin.</summary>
    public string AiDisabledOperations { get; set; } = string.Empty;

    /// <summary>Ask Nexa messages one user may send per hour, by role ("Supervisor=30;Pickers=10"). A role not listed is unlimited. Set only by a Platform Admin.</summary>
    public string AiRoleHourlyLimits { get; set; } = string.Empty;

    /// <summary>Monthly AI spending allowance in US dollars; null = no cap. When the month's estimated cost reaches it, Ask Nexa pauses
    /// until the next month. Set only by a Platform Admin.</summary>
    public decimal? AiMonthlyBudgetUsd { get; set; }

    /// <summary>The Platform Admin dashboard warns when the month's cost passes this percentage of the budget.</summary>
    public int AiBudgetAlertPercent { get; set; } = 80;
}
