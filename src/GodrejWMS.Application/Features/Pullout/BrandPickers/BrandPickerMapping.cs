using FluentValidation;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Pullout.BrandPickers;

/// <summary>A user who can be given brands: an active user with the Pickers role.</summary>
public sealed record BrandPickerUserDto(string UserId, string FullName, string Email);

public sealed record BrandPickerBrandDto(int BrandId, string Code, string? Description);

public sealed record BrandPickerAssignmentDto(string UserId, int BrandId);

public sealed record BrandPickerMappingDto(
    IReadOnlyList<BrandPickerUserDto> Pickers,
    IReadOnlyList<BrandPickerBrandDto> Brands,
    IReadOnlyList<BrandPickerAssignmentDto> Assignments);

/// <summary>Everything the mapping screen needs: the pickers, the active brands and who has which.</summary>
[RequiresPermission(PermissionKeys.Pullout.AssignBrandPickers)]
public sealed record GetBrandPickerMappingQuery : IRequest<BrandPickerMappingDto>;

/// <summary>Replaces the brands of one picker with exactly <paramref name="BrandIds"/> (none clears the picker's mapping).</summary>
[RequiresPermission(PermissionKeys.Pullout.AssignBrandPickers)]
public sealed record SetPickerBrandsCommand(string UserId, IReadOnlyList<int> BrandIds) : IRequest<int>;

public sealed class SetPickerBrandsValidator : AbstractValidator<SetPickerBrandsCommand>
{
    public SetPickerBrandsValidator()
    {
        RuleFor(x => x.UserId).NotEmpty().WithMessage("Select a picker.");
        RuleFor(x => x.BrandIds).NotNull();
    }
}

internal static class BrandPickers
{
    /// <summary>The role whose users the mapping is for. Supervisors and admins can also open pick-lists, but they are not "pickers" here:
    /// they have no brands mapped and always see the whole list.</summary>
    public const string PickerRole = "Pickers";

    public static async Task<List<BrandPickerUserDto>> PickersAsync(
        IApplicationDbContext db, IUserManagementService users, CancellationToken cancellationToken)
    {
        return (await users.ListUsersAsync(cancellationToken))
            .Where(u => u.IsActive && u.Roles.Contains(PickerRole, StringComparer.OrdinalIgnoreCase))
            .Select(u => new BrandPickerUserDto(u.UserId, u.FullName, u.Email))
            .OrderBy(u => u.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

public sealed class GetBrandPickerMappingHandler(IApplicationDbContext db, IUserManagementService users)
    : IRequestHandler<GetBrandPickerMappingQuery, BrandPickerMappingDto>
{
    public async Task<BrandPickerMappingDto> Handle(GetBrandPickerMappingQuery request, CancellationToken cancellationToken)
    {
        var pickers = await BrandPickers.PickersAsync(db, users, cancellationToken);
        var brands = await db.Brands.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.Code)
            .Select(b => new BrandPickerBrandDto(b.Id, b.Code, b.Description)).ToListAsync(cancellationToken);
        var assignments = await db.BrandPickerAssignments.AsNoTracking()
            .Select(a => new BrandPickerAssignmentDto(a.UserId, a.BrandId)).ToListAsync(cancellationToken);
        return new BrandPickerMappingDto(pickers, brands, assignments);
    }
}

public sealed class SetPickerBrandsHandler(
    IApplicationDbContext db, IUserManagementService users, IDateTimeProvider clock, ICurrentUserService currentUser)
    : IRequestHandler<SetPickerBrandsCommand, int>
{
    public async Task<int> Handle(SetPickerBrandsCommand request, CancellationToken cancellationToken)
    {
        if ((await BrandPickers.PickersAsync(db, users, cancellationToken)).All(p => p.UserId != request.UserId))
        {
            throw new InvalidOperationException("Brands can only be mapped to an active picker.");
        }

        var wanted = request.BrandIds.Distinct().ToList();
        var known = await db.Brands.Where(b => wanted.Contains(b.Id)).Select(b => b.Id).ToListAsync(cancellationToken);
        var unknown = wanted.Except(known).ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidOperationException("One of the selected brands no longer exists. Refresh the page and try again.");
        }

        var current = await db.BrandPickerAssignments.Where(a => a.UserId == request.UserId).ToListAsync(cancellationToken);
        db.BrandPickerAssignments.RemoveRange(current.Where(a => !wanted.Contains(a.BrandId)));
        var now = clock.UtcNow;
        foreach (var brandId in wanted.Except(current.Select(a => a.BrandId)))
        {
            db.BrandPickerAssignments.Add(new Domain.Entities.BrandPickerAssignment
            {
                UserId = request.UserId, BrandId = brandId, AssignedAt = now, AssignedByUserName = currentUser.UserName
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return wanted.Count;
    }
}
