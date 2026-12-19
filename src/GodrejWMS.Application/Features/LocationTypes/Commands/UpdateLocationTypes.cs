using GodrejWMS.Application.Common.Permissions;
using FluentValidation;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.LocationTypes.Commands;

/// <summary>One row of the Location Types screen. The behaviour switches are optional: null keeps the stored value, so older callers that only
/// send names and sort order change nothing else.</summary>
public sealed record LocationTypeAssignment(
    int Id, string DisplayName, string? Description, int SortOrder, bool IsActive,
    bool? AllowMixedMaterials = null, bool? AllowPkmMixing = null, bool? AutoPutaway = null, int? DefaultMaxPallets = null); // DefaultMaxPallets: null keeps, 0 clears

/// <summary>
/// Updates the editable fields of the location types in one save: name, description, sort, active and the storage behaviour
/// (mixed materials, PKM mixing, automatic put-away, default pallets per location). The Id/Code pairing is fixed.
/// The system Virtual type keeps its behaviour; only its name, description and sort order can change.
/// </summary>
[RequiresPermission(PermissionKeys.Masters.Edit, PermissionKeys.Masters.Deactivate)]
public sealed record UpdateLocationTypesCommand(IReadOnlyList<LocationTypeAssignment> Assignments) : IRequest;

public sealed class UpdateLocationTypesValidator : AbstractValidator<UpdateLocationTypesCommand>
{
    public UpdateLocationTypesValidator()
    {
        RuleFor(x => x.Assignments).Must(a => a.Select(m => m.Id).Distinct().Count() == a.Count)
            .WithMessage("Each location type may only appear once.");
        RuleForEach(x => x.Assignments).ChildRules(a =>
        {
            a.RuleFor(m => m.DisplayName).NotEmpty().MaximumLength(100);
            a.RuleFor(m => m.Description).MaximumLength(300);
            a.RuleFor(m => m.SortOrder).GreaterThanOrEqualTo(0);
            a.RuleFor(m => m.DefaultMaxPallets).InclusiveBetween(0, 99).When(m => m.DefaultMaxPallets.HasValue)
                .WithMessage("Default pallets per location must be between 1 and 99 (0 clears it).");
        });
    }
}

public sealed class UpdateLocationTypesHandler(IApplicationDbContext db, IDateTimeProvider clock, ICurrentUserService currentUser)
    : IRequestHandler<UpdateLocationTypesCommand>
{
    public async Task Handle(UpdateLocationTypesCommand request, CancellationToken cancellationToken)
    {
        var byId = await db.LocationTypes.ToDictionaryAsync(l => l.Id, cancellationToken);

        foreach (var assignment in request.Assignments)
        {
            if (!byId.TryGetValue(assignment.Id, out var row))
            {
                continue;
            }

            row.DisplayName = assignment.DisplayName.Trim();
            row.Description = string.IsNullOrWhiteSpace(assignment.Description) ? null : assignment.Description.Trim();
            row.SortOrder = assignment.SortOrder;
            if (row.Id == LocationTypeIds.Virtual)
            {
                // System type: always active, behaviour fixed.
                row.UpdatedAt = clock.UtcNow;
                row.UpdatedByUserId = currentUser.UserId;
                continue;
            }

            row.IsActive = assignment.IsActive;
            if (assignment.AllowMixedMaterials is { } mixed) row.AllowMixedMaterials = mixed;
            if (assignment.AllowPkmMixing is { } pkm) row.AllowPkmMixing = pkm;
            if (assignment.AutoPutaway is { } auto) row.AutoPutaway = auto;
            if (assignment.DefaultMaxPallets is { } pallets)
            {
                row.DefaultMaxPallets = pallets == 0 ? null : pallets; // 0 clears the default
            }
            row.UpdatedAt = clock.UtcNow;
            row.UpdatedByUserId = currentUser.UserId;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
