using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Inward.Queries;

/// <summary>The rows of an inward upload that could not be put away, with the ids needed to fix them.</summary>
[RequiresPermission(PermissionKeys.Inward.View, PermissionKeys.Inward.Create, PermissionKeys.Inward.Edit, PermissionKeys.Menu.ViewInward)]
public sealed record GetInwardUnsavedLinesQuery(string ReferenceNumber) : IRequest<IReadOnlyList<InwardUnsavedLineRowDto>>;

public sealed record InwardUnsavedLineRowDto(int Id, int? SourceRow, string Code, string? Description, decimal QuantityBoxes, string Kind, string Reason, int? MfgMonth);

public sealed class GetInwardUnsavedLinesHandler(IApplicationDbContext db) : IRequestHandler<GetInwardUnsavedLinesQuery, IReadOnlyList<InwardUnsavedLineRowDto>>
{
    public async Task<IReadOnlyList<InwardUnsavedLineRowDto>> Handle(GetInwardUnsavedLinesQuery request, CancellationToken cancellationToken)
    {
        var reference = request.ReferenceNumber.Trim();
        var transactionId = await db.InwardTransactions.AsNoTracking().Where(t => t.ReferenceNumber == reference).Select(t => (int?)t.Id).FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("GRN", reference);

        return await db.InwardUnsavedLines.AsNoTracking().Where(u => u.InwardTransactionId == transactionId)
            .OrderBy(u => u.SourceRow ?? int.MaxValue).ThenBy(u => u.Id)
            .Select(u => new InwardUnsavedLineRowDto(u.Id, u.SourceRow, u.CodeText, u.Description, u.QuantityBoxes, u.Kind.ToString(), u.Reason, u.MfgMonth))
            .ToListAsync(cancellationToken);
    }
}
