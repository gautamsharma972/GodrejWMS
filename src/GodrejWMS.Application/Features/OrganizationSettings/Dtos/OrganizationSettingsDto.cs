namespace GodrejWMS.Application.Features.OrganizationSettings.Dtos;

public sealed record OrganizationSettingsDto(
    int? MaxUsers,
    int? MaxWarehouses,
    int CurrentUserCount,
    int CurrentWarehouseCount,
    bool ProductivityAnalysisEnabled = false,
    bool AiChatEnabled = false,
    bool AiImportsEnabled = false,
    IReadOnlyList<string>? AiDisabledOperations = null,
    IReadOnlyDictionary<string, int>? AiRoleHourlyLimits = null,
    IReadOnlyList<string>? RoleNames = null);
