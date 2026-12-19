using GodrejWMS.Application.Common.Permissions;
using FluentValidation;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Warehouses.Commands;

/// <remarks><c>AllowPkmMixing</c> is deprecated and ignored: PKM mixing is set per location type on the Location Types screen.</remarks>
[RequiresPermission(PermissionKeys.Masters.Create)]
public sealed record CreateWarehouseCommand(
    string Code, string Name, int WarehouseCategoryId, int CityId, string? Address, bool AllowPkmMixing = true) : IRequest<int>;

public sealed class CreateWarehouseValidator : AbstractValidator<CreateWarehouseCommand>
{
    public CreateWarehouseValidator(IApplicationDbContext db)
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(32)
            .MustAsync(async (code, ct) => !await db.Warehouses.AnyAsync(w => w.Code == code.Trim(), ct))
            .WithMessage("A warehouse with this code already exists.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(160);
        RuleFor(x => x.Address).MaximumLength(500);
        RuleFor(x => x.WarehouseCategoryId)
            .MustAsync(async (id, ct) => await db.WarehouseCategories.AnyAsync(c => c.Id == id, ct))
            .WithMessage("Warehouse category is invalid.");
        // Every warehouse must resolve to a valid city -> state -> region (spec 2.5): the City FK
        // alone is sufficient since State/Region are derived through it, not duplicated here.
        RuleFor(x => x.CityId)
            .MustAsync(async (id, ct) => await db.Cities.AnyAsync(c => c.Id == id, ct))
            .WithMessage("City is invalid.");
        // Platform-Admin-configured cap on warehouse count - null means unlimited, the seeded
        // default, so this is a no-op until a limit is explicitly set.
        RuleFor(x => x)
            .MustAsync(async (_, ct) =>
            {
                var maxWarehouses = await db.OrganizationSettings.Select(s => s.MaxWarehouses).SingleOrDefaultAsync(ct);
                if (maxWarehouses is null) return true;
                return await db.Warehouses.CountAsync(ct) < maxWarehouses;
            })
            .WithMessage("The organization's warehouse limit has been reached. Contact your administrator to increase it.");
    }
}

public sealed class CreateWarehouseHandler(IApplicationDbContext db)
    : IRequestHandler<CreateWarehouseCommand, int>
{
    public async Task<int> Handle(CreateWarehouseCommand request, CancellationToken cancellationToken)
    {
        var warehouse = new Warehouse
        {
            Code = request.Code.Trim(),
            Name = request.Name.Trim(),
            WarehouseCategoryId = request.WarehouseCategoryId,
            CityId = request.CityId,
            Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim(),
            IsActive = true
        };
        db.Warehouses.Add(warehouse);
        await db.SaveChangesAsync(cancellationToken);

        // The hidden overflow rack and number counter for virtual locations, created up front so the first overflow placements
        // of two concurrent uploads have nothing to create.
        db.Racks.Add(new Rack
        {
            WarehouseId = warehouse.Id,
            Code = $"OV{warehouse.Id}",
            Name = "Overflow (virtual locations)",
            Columns = 0,
            Levels = 1,
            IsActive = true,
            IsSystem = true
        });
        db.VirtualLocationSequences.Add(new VirtualLocationSequence { WarehouseId = warehouse.Id });
        await db.SaveChangesAsync(cancellationToken);
        return warehouse.Id;
    }
}
