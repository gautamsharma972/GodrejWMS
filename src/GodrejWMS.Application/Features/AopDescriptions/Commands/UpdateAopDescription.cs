using GodrejWMS.Application.Common.Permissions;
using FluentValidation;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.AopDescriptions.Commands;

/// <remarks>The storage fields are set exactly as sent: null clears them (no restriction / Material Master pallet size).</remarks>
[RequiresPermission(PermissionKeys.Masters.Edit, PermissionKeys.Masters.Deactivate)]
public sealed record UpdateAopDescriptionCommand(
    int Id,
    string Code,
    string? Description,
    bool IsActive,
    StorageMode? StorageMode = null,
    int? MaxRackLevel = null,
    int? FloorPalletCapacityBoxes = null) : IRequest;

public sealed class UpdateAopDescriptionValidator : AbstractValidator<UpdateAopDescriptionCommand>
{
    public UpdateAopDescriptionValidator(IApplicationDbContext db)
    {
        RuleFor(x => x.Id).GreaterThan(0);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(50)
            .MustAsync(async (command, code, ct) => !await db.AopDescriptions.AnyAsync(x => x.Id != command.Id && x.Code == code.Trim(), ct))
            .WithMessage("An AOP description with this code already exists.");
        RuleFor(x => x.Description).MaximumLength(200);
        RuleFor(x => x.MaxRackLevel).InclusiveBetween(1, 20).When(x => x.MaxRackLevel.HasValue);
        RuleFor(x => x.FloorPalletCapacityBoxes).InclusiveBetween(1, 99999).When(x => x.FloorPalletCapacityBoxes.HasValue)
            .WithMessage("Floor pallet size must be a positive number of boxes.");
        RuleFor(x => x.StorageMode).IsInEnum().When(x => x.StorageMode.HasValue);
    }
}

public sealed class UpdateAopDescriptionHandler(IApplicationDbContext db, IDateTimeProvider clock, ICurrentUserService currentUser) : IRequestHandler<UpdateAopDescriptionCommand>
{
    public async Task Handle(UpdateAopDescriptionCommand request, CancellationToken cancellationToken)
    {
        var entity = await db.AopDescriptions.FindAsync([request.Id], cancellationToken) ?? throw new NotFoundException(nameof(AopDescription), request.Id);
        entity.Code = request.Code.Trim();
        entity.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        entity.IsActive = request.IsActive;
        entity.StorageMode = request.StorageMode;
        entity.MaxRackLevel = request.MaxRackLevel;
        await StorageRuleFields.SetPalletSizeAsync(db, entity.Id, null, LocationTypeIds.Floor, request.FloorPalletCapacityBoxes,
            clock.UtcNow, currentUser.UserId, cancellationToken);
        entity.UpdatedAt = clock.UtcNow;
        entity.UpdatedByUserId = currentUser.UserId;
        await db.SaveChangesAsync(cancellationToken);
    }
}
