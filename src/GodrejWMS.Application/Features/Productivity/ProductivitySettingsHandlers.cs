using FluentValidation;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Productivity;

[RequiresPermission(PermissionKeys.Reports.Productivity)]
public sealed record SaveProductivitySettingsCommand(
    int ShiftStartMinutes, int ShiftEndMinutes, int WeeklyOffMask, string TimeZoneId, int InwardTargetMinutes, int OutwardTargetMinutes)
    : IRequest<ProductivitySettingsDto>;

public sealed class SaveProductivitySettingsValidator : AbstractValidator<SaveProductivitySettingsCommand>
{
    public SaveProductivitySettingsValidator()
    {
        RuleFor(x => x.ShiftStartMinutes).InclusiveBetween(0, 24 * 60 - 1).WithMessage("Enter a valid shift start time.");
        RuleFor(x => x.ShiftEndMinutes).InclusiveBetween(0, 24 * 60 - 1).WithMessage("Enter a valid shift end time.");
        RuleFor(x => x.WeeklyOffMask).InclusiveBetween(0, 126).WithMessage("At least one day of the week must be a working day.");
        RuleFor(x => x.TimeZoneId).NotEmpty().MaximumLength(100)
            .Must(id => id is not null && TimeZoneInfo.TryFindSystemTimeZoneById(id, out _)).WithMessage("Unknown time zone.");
        RuleFor(x => x.InwardTargetMinutes).InclusiveBetween(1, 30 * 24 * 60).WithMessage("Inward target must be more than zero.");
        RuleFor(x => x.OutwardTargetMinutes).InclusiveBetween(1, 30 * 24 * 60).WithMessage("Outward target must be more than zero.");
    }
}

public sealed class SaveProductivitySettingsHandler(IApplicationDbContext db, IDateTimeProvider clock, ICurrentUserService currentUser)
    : IRequestHandler<SaveProductivitySettingsCommand, ProductivitySettingsDto>
{
    public async Task<ProductivitySettingsDto> Handle(SaveProductivitySettingsCommand request, CancellationToken cancellationToken)
    {
        var settings = await db.ProductivitySettings.FirstOrDefaultAsync(s => s.Id == ProductivitySettings.SingleRowId, cancellationToken);
        if (settings is null)
        {
            settings = new ProductivitySettings();
            db.ProductivitySettings.Add(settings);
        }

        settings.ShiftStartMinutes = request.ShiftStartMinutes;
        settings.ShiftEndMinutes = request.ShiftEndMinutes;
        settings.WeeklyOffMask = request.WeeklyOffMask;
        settings.TimeZoneId = request.TimeZoneId.Trim();
        settings.InwardTargetMinutes = request.InwardTargetMinutes;
        settings.OutwardTargetMinutes = request.OutwardTargetMinutes;
        settings.UpdatedAt = clock.UtcNow;
        settings.UpdatedByUserName = currentUser.UserName;
        await db.SaveChangesAsync(cancellationToken);
        return ProductivityContext.ToDto(settings);
    }
}
