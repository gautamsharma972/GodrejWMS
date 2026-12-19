using GodrejWMS.Application.Common.Permissions;
using FluentValidation;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.AopDescriptions.Commands;

[RequiresPermission(PermissionKeys.Masters.Create)]
public sealed record CreateAopDescriptionCommand(
    string Code,
    string? Description,
    StorageMode? StorageMode = null,
    int? MaxRackLevel = null,
    int? FloorPalletCapacityBoxes = null) : IRequest<int>;

public sealed class CreateAopDescriptionValidator : AbstractValidator<CreateAopDescriptionCommand>
{
    public CreateAopDescriptionValidator(IApplicationDbContext db)
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(50)
            .MustAsync(async (code, ct) => !await db.AopDescriptions.AnyAsync(x => x.Code == code.Trim(), ct))
            .WithMessage("An AOP description with this code already exists.");
        RuleFor(x => x.Description).MaximumLength(200);
        RuleFor(x => x.MaxRackLevel).InclusiveBetween(1, 20).When(x => x.MaxRackLevel.HasValue);
        RuleFor(x => x.FloorPalletCapacityBoxes).InclusiveBetween(1, 99999).When(x => x.FloorPalletCapacityBoxes.HasValue)
            .WithMessage("Floor pallet size must be a positive number of boxes.");
        RuleFor(x => x.StorageMode).IsInEnum().When(x => x.StorageMode.HasValue);
    }
}

public sealed class CreateAopDescriptionHandler(IApplicationDbContext db, IDateTimeProvider clock, ICurrentUserService currentUser)
    : IRequestHandler<CreateAopDescriptionCommand, int>
{
    public async Task<int> Handle(CreateAopDescriptionCommand request, CancellationToken cancellationToken)
    {
        var entity = new AopDescription
        {
            Code = request.Code.Trim(),
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            StorageMode = request.StorageMode,
            MaxRackLevel = request.MaxRackLevel,
            IsActive = true,
            CreatedAt = clock.UtcNow,
            CreatedByUserId = currentUser.UserId
        };
        db.AopDescriptions.Add(entity);
        if (request.FloorPalletCapacityBoxes is { } floorSize)
        {
            StorageRuleFields.AddPalletSize(db, entity, null, LocationTypeIds.Floor, floorSize, clock.UtcNow, currentUser.UserId);
        }

        await db.SaveChangesAsync(cancellationToken);
        return entity.Id;
    }
}
