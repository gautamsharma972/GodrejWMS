using GodrejWMS.Application.Features.CycleCount;
using GodrejWMS.Application.Common.Permissions;
using FluentValidation;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Inward.Dtos;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Inward.Commands;

/// <summary>
/// Uploads (or manually enters) an inward order as a pending GRN: the reference number is given now and the requested lines are
/// stored, but nothing is allocated, reserved or posted. Initiate Unloading (<see cref="InitiateInwardCommand"/>) does that later,
/// exactly as this upload used to do it at once. The cycle-count freeze and the duplicate-upload check still apply here.
/// </summary>
[RequiresPermission(PermissionKeys.Inward.Create)]
public sealed record SubmitInwardCommand(
    IReadOnlyList<SubmitInwardLine> Lines, int WarehouseId,
    string? VehicleNumber = null, string? LrNumber = null, string? ReceivedFrom = null,
    string? UploadHeaderJson = null,
    IReadOnlyList<InwardUnsavedLineInput>? UnreadableRows = null,
    bool CheckDuplicateUpload = false) : IRequest<InwardResultDto>;

public sealed record SubmitInwardLine(long MaterialCode, decimal QuantityBoxes, string MfgMonthText, string? Description = null);

public sealed class SubmitInwardValidator : AbstractValidator<SubmitInwardCommand>
{
    public SubmitInwardValidator(IWarehouseAccessService warehouseAccess)
    {
        RuleFor(x => x.WarehouseId)
            .MustAsync((id, ct) => warehouseAccess.HasAccessAsync(id, ct))
            .WithMessage("Warehouse is not assigned to you.");
        RuleFor(x => x.Lines).NotEmpty();
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.MaterialCode).GreaterThan(0);
            line.RuleFor(l => l.QuantityBoxes).GreaterThan(0);
            line.RuleFor(l => l.QuantityBoxes).Must(decimal.IsInteger).WithMessage("Quantity must be a whole number (no decimals).");
            line.RuleFor(l => l.MfgMonthText)
                .Must(text => MfgMonthParser.TryParse(text, out _))
                .WithMessage("Mfg Month must look like 'MAR|2010'.");
        });
    }
}

public sealed class SubmitInwardHandler(
    IApplicationDbContext db,
    IUnitOfWork uow,
    IDateTimeProvider clock,
    ICurrentUserService currentUser) : IRequestHandler<SubmitInwardCommand, InwardResultDto>
{
    public async Task<InwardResultDto> Handle(SubmitInwardCommand request, CancellationToken cancellationToken)
    {
        // One GRN line per material + Mfg Month: sheet rows repeating the same material and PKM are added together
        // before allocating. Left separate, each row would be allocated on its own and the same pallet would be split
        // across rows (e.g. 38 + 16 on one 54-box location) instead of reading as a single 54.
        var requestLines = request.Lines
            .GroupBy(l => (l.MaterialCode, Pkm: MfgMonthParser.TryParse(l.MfgMonthText, out var key) ? key.ToString() : l.MfgMonthText.Trim().ToUpperInvariant()))
            .Select(g => new SubmitInwardLine(
                g.Key.MaterialCode,
                g.Sum(l => l.QuantityBoxes),
                g.First().MfgMonthText,
                g.Select(l => l.Description).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d))))
            .ToList();

        return await InwardSubmissionLogic.RunOrderAsync(uow, ct => RunAsync(request, requestLines, ct), cancellationToken);
    }

    private async Task<InwardResultDto> RunAsync(SubmitInwardCommand request, List<SubmitInwardLine> requestLines, CancellationToken cancellationToken)
    {
        // Stock must stand still while the warehouse is being cycle-counted (this covers manual entry, every upload and the API).
        await CycleCountFreeze.EnsureNotFrozenAsync(db, clock, request.WarehouseId, cancellationToken);
        var materialCodes = requestLines.Select(l => l.MaterialCode).ToList();
        var materialsByCode = await db.Materials
            .Where(m => m.IsActive && materialCodes.Contains(m.MaterialNumber))
            .ToDictionaryAsync(m => m.MaterialNumber, cancellationToken);

        // Re-uploading the same file must not create it twice (a pending order counts; a rejected one does not).
        var uploadHash = UploadFingerprint.Compute(
            request.WarehouseId,
            [request.VehicleNumber, request.LrNumber, request.ReceivedFrom],
            requestLines.Select(l => $"{l.MaterialCode}|{(MfgMonthParser.TryParse(l.MfgMonthText, out var key) ? key.ToString() : l.MfgMonthText.Trim().ToUpperInvariant())}|{l.QuantityBoxes}"));
        // Only file uploads are guarded: two manual entries of the same material/quantity are legitimate separate receipts.
        var duplicate = request.CheckDuplicateUpload
            ? await InwardSubmissionLogic.FindDuplicateAsync(db, request.WarehouseId, uploadHash, clock.UtcNow, cancellationToken)
            : null;
        if (duplicate is not null)
        {
            throw new InvalidOperationException(
                $"This file was already uploaded as {duplicate} within the last 24 hours, so it was not saved again. Reject {duplicate} first if it must be uploaded again.");
        }

        var createdAt = clock.UtcNow;
        var transaction = new InwardTransaction
        {
            WarehouseId = request.WarehouseId,
            ReferenceNumber = await InwardSubmissionLogic.NextReferenceAsync(db, createdAt, cancellationToken),
            CreatedAt = createdAt,
            CreatedByUserId = currentUser.UserId,
            VehicleNumber = request.VehicleNumber,
            LrNumber = request.LrNumber,
            ReceivedFrom = request.ReceivedFrom,
            UploadHeaderJson = request.UploadHeaderJson,
            Status = Domain.Enums.OrderStatus.Draft,
            UploadFingerprint = uploadHash
        };

        db.InwardTransactions.Add(transaction);
        var resultLines = new List<InwardLineResultDto>();

        foreach (var line in requestLines)
        {
            if (!materialsByCode.TryGetValue(line.MaterialCode, out var material))
            {
                var mfgMonthLabel = MfgMonthParser.TryParse(line.MfgMonthText, out var unknownMaterialMfgMonth)
                    ? MfgMonthParser.Format(unknownMaterialMfgMonth)
                    : line.MfgMonthText;
                resultLines.Add(new InwardLineResultDto(
                    line.MaterialCode, InwardDownloadMapper.NameOrPlaceholder(line.Description), mfgMonthLabel, line.QuantityBoxes, 0,
                    Domain.Enums.AllocationStatus.Failed, "Material code not found in Material Master.", [], IsConfirmed: true));
                transaction.UnsavedLines.Add(new Domain.Entities.InwardUnsavedLine
                {
                    CodeText = line.MaterialCode.ToString(),
                    Description = string.IsNullOrWhiteSpace(line.Description) ? null : line.Description.Trim(),
                    QuantityBoxes = line.QuantityBoxes,
                    Kind = Domain.Entities.InwardUnsavedLineKind.UnknownMaterial,
                    Reason = "Material code not found in Material Master.",
                    MfgMonth = MfgMonthParser.TryParse(line.MfgMonthText, out var unsavedMfgMonth) ? unsavedMfgMonth : null
                });
                continue;
            }

            MfgMonthParser.TryParse(line.MfgMonthText, out var mfgMonth);
            InwardSubmissionLogic.AddPendingLine(transaction, material, mfgMonth, line.QuantityBoxes);
            resultLines.Add(new InwardLineResultDto(
                material.MaterialNumber, material.Description, MfgMonthParser.Format(mfgMonth), line.QuantityBoxes, 0,
                Domain.Enums.AllocationStatus.Pending, InwardSubmissionLogic.PendingRemark, [], IsConfirmed: false));
        }

        // Sheet rows that could not even be read as a material line still carry boxes: record them against the
        // GRN so the inbound volume is the whole upload and nothing disappears silently.
        foreach (var unreadable in request.UnreadableRows ?? [])
        {
            transaction.UnsavedLines.Add(new Domain.Entities.InwardUnsavedLine
            {
                CodeText = unreadable.CodeText,
                Description = string.IsNullOrWhiteSpace(unreadable.Description) ? null : unreadable.Description.Trim(),
                QuantityBoxes = unreadable.QuantityBoxes,
                Kind = Domain.Entities.InwardUnsavedLineKind.UnreadableRow,
                Reason = unreadable.Reason,
                SourceRow = unreadable.SourceRow
            });
        }

        await db.SaveChangesAsync(cancellationToken);

        return new InwardResultDto(
            transaction.Id, transaction.ReferenceNumber, transaction.CreatedAt, resultLines,
            IsConfirmed: false,
            VehicleNumber: transaction.VehicleNumber,
            LrNumber: transaction.LrNumber,
            UploadHeaderJson: transaction.UploadHeaderJson,
            ReceivedFrom: transaction.ReceivedFrom,
            UnsavedLines: InwardUnsavedLineMapper.From(transaction),
            IsPending: true);
    }
}
