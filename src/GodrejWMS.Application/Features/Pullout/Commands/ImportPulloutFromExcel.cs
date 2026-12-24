using GodrejWMS.Application.Common.Permissions;
using FluentValidation;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Pullout.Dtos;
using MediatR;

namespace GodrejWMS.Application.Features.Pullout.Commands;

/// <summary>Bulk pullout upload: parses a "Format inventory pullout-upload" shaped Excel file, then delegates to <see cref="SubmitPulloutCommand"/>.</summary>
[RequiresPermission(PermissionKeys.Pullout.Create)]
public sealed record ImportPulloutFromExcelCommand(Stream FileStream, int WarehouseId) : IRequest<PulloutResultDto>;

public sealed class ImportPulloutFromExcelValidator : AbstractValidator<ImportPulloutFromExcelCommand>
{
    public ImportPulloutFromExcelValidator()
    {
        RuleFor(x => x.FileStream).NotNull();
    }
}

public sealed class ImportPulloutFromExcelHandler(IExcelService excel, IMediator mediator, IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<ImportPulloutFromExcelCommand, PulloutResultDto>
{
    public async Task<PulloutResultDto> Handle(ImportPulloutFromExcelCommand request, CancellationToken cancellationToken)
    {
        var (rows, headerFields, indentText) = excel.ReadPulloutUpload(request.FileStream);

        var clientIndentNumber = await PulloutIndentDuplicateGuard.CheckAsync(db, indentText, cancellationToken);
        // Same vehicle + destination already today (IST) -> duplicate, nothing is created.
        await PulloutVehicleDuplicateGuard.EnsureNotDuplicateAsync(db, clock, headerFields?.VehicleNumber, rows.Select(r => r.PlantName), cancellationToken);

        var lines = rows
            .Select(r => new SubmitPulloutLine(r.MaterialCode, r.QuantityBoxes, r.PlantName, r.Priority, r.MaterialDescription))
            .ToList();

        return await mediator.Send(
            new SubmitPulloutCommand(lines, HeaderFields: headerFields, WarehouseId: request.WarehouseId, ClientIndentNumber: clientIndentNumber, CheckDuplicateUpload: true),
            cancellationToken);
    }
}
