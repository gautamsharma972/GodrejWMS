using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Inward.Dtos;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Application.Features.Pullout.Dtos;
using MediatR;

namespace GodrejWMS.Infrastructure.Tests;

// An upload now only saves a pending order; Initiate Unloading / Initiate Loading does what the upload used to do.
// The tests written for "posted on upload" use these: upload, then Initiate at once, returning what Initiate returns.
// A result that is not pending (a duplicate upload answered with the order already saved, a preview, a legacy confirm) is returned as is.

internal sealed class PostingSubmitInwardHandler(
    IApplicationDbContext db,
    IInwardPlacementService placement,
    IUnitOfWork uow,
    IDateTimeProvider clock,
    ICurrentUserService currentUser) : IRequestHandler<SubmitInwardCommand, InwardResultDto>
{
    public async Task<InwardResultDto> Handle(SubmitInwardCommand request, CancellationToken cancellationToken)
    {
        var uploaded = await new SubmitInwardHandler(db, uow, clock, currentUser).Handle(request, cancellationToken);
        if (!uploaded.IsPending) return uploaded;
        return await new InitiateInwardHandler(db, placement, uow, clock, currentUser)
            .Handle(new InitiateInwardCommand(uploaded.Id), cancellationToken);
    }
}

internal sealed class PostingSubmitInwardWithoutPkmHandler(
    IApplicationDbContext db,
    IInwardPlacementService placement,
    IUnitOfWork uow,
    IDateTimeProvider clock,
    ICurrentUserService currentUser) : IRequestHandler<SubmitInwardWithoutPkmCommand, InwardResultDto>
{
    public async Task<InwardResultDto> Handle(SubmitInwardWithoutPkmCommand request, CancellationToken cancellationToken)
    {
        var uploaded = await new SubmitInwardWithoutPkmHandler(db, uow, clock, currentUser).Handle(request, cancellationToken);
        if (!uploaded.IsPending) return uploaded;
        return await new InitiateInwardHandler(db, placement, uow, clock, currentUser)
            .Handle(new InitiateInwardCommand(uploaded.Id), cancellationToken);
    }
}

internal sealed class PostingSubmitPulloutHandler(
    IApplicationDbContext db,
    IPulloutAllocationService allocator,
    IStockPostingService posting,
    IUnitOfWork uow,
    IDateTimeProvider clock,
    ICurrentUserService currentUser) : IRequestHandler<SubmitPulloutCommand, PulloutResultDto>
{
    public async Task<PulloutResultDto> Handle(SubmitPulloutCommand request, CancellationToken cancellationToken)
    {
        var uploaded = await new SubmitPulloutHandler(db, allocator, posting, uow, clock, currentUser).Handle(request, cancellationToken);
        if (!uploaded.IsPending) return uploaded;
        return await new InitiatePulloutHandler(db, allocator, posting, uow, clock, currentUser)
            .Handle(new InitiatePulloutCommand(uploaded.Id), cancellationToken);
    }
}
