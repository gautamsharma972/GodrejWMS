using FluentValidation;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Inward.Commands;

/// <summary>Fixes ONE row of an inward upload that could not be put away (unknown or unreadable material code, bad quantity), using values the
/// user corrected, and places it on the same GRN. Same mechanism as <see cref="RetryInwardUnsavedLinesCommand"/>, but takes the corrected values
/// and works for any unsaved row, not only unknown materials.</summary>
[RequiresPermission(PermissionKeys.Inward.Create, PermissionKeys.Inward.Edit)]
public sealed record FixInwardUnsavedLineCommand(int UnsavedLineId, long MaterialCode, decimal QuantityBoxes, string? MfgMonthText)
    : IRequest<FixInwardUnsavedLineResult>;

public sealed record FixInwardUnsavedLineResult(int TransactionId, string ReferenceNumber, decimal PlacedBoxes);

public sealed class FixInwardUnsavedLineValidator : AbstractValidator<FixInwardUnsavedLineCommand>
{
    public FixInwardUnsavedLineValidator()
    {
        RuleFor(x => x.UnsavedLineId).GreaterThan(0);
        RuleFor(x => x.MaterialCode).GreaterThan(0);
        RuleFor(x => x.QuantityBoxes).GreaterThan(0).Must(q => q == decimal.Truncate(q)).WithMessage("Quantity must be a whole number of boxes.");
    }
}

public sealed class FixInwardUnsavedLineHandler(IApplicationDbContext db, IInwardPlacementService placement, IUnitOfWork uow)
    : IRequestHandler<FixInwardUnsavedLineCommand, FixInwardUnsavedLineResult>
{
    public Task<FixInwardUnsavedLineResult> Handle(FixInwardUnsavedLineCommand request, CancellationToken cancellationToken) =>
        InwardSubmissionLogic.RunOrderAsync(uow, ct => RunAsync(request, ct), cancellationToken);

    private async Task<FixInwardUnsavedLineResult> RunAsync(FixInwardUnsavedLineCommand request, CancellationToken cancellationToken)
    {
        var line = await db.InwardUnsavedLines.Include(u => u.InwardTransaction)
            .FirstOrDefaultAsync(u => u.Id == request.UnsavedLineId, cancellationToken)
            ?? throw new NotFoundException(nameof(InwardUnsavedLine), request.UnsavedLineId);
        var transaction = line.InwardTransaction;
        if (transaction.IsRejected) throw new InvalidOperationException("This GRN has been rejected and its lines can't be allocated.");
        GodrejWMS.Application.Common.OrderGuards.EnsureStarted(transaction);

        var material = await db.Materials.FirstOrDefaultAsync(m => m.IsActive && m.MaterialNumber == request.MaterialCode, cancellationToken)
            ?? throw new InvalidOperationException($"Material {request.MaterialCode} was not found among the active materials.");

        int? mfgMonth = null;
        if (!transaction.IsPkmless)
        {
            var parsed = request.MfgMonthText is not null && MfgMonthParser.TryParse(request.MfgMonthText, out var month) ? month : (int?)null;
            mfgMonth = parsed ?? line.MfgMonth ?? throw new InvalidOperationException("This GRN needs a manufacturing month (PKM) for the line.");
        }

        // Removed in the same save that adds the new line, so the quantity is never counted twice or lost.
        db.InwardUnsavedLines.Remove(line);
        var placed = await placement.PlaceLineAsync(transaction, material, request.QuantityBoxes, mfgMonth, transaction.WarehouseId, cancellationToken);
        return new FixInwardUnsavedLineResult(transaction.Id, transaction.ReferenceNumber, placed.Allocation.AllocatedQuantityBoxes);
    }
}
