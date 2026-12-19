using FluentValidation;
using GodrejWMS.Application.Common.Exceptions;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace GodrejWMS.Application.Features.Locations.Commands;

/// <summary>What adding a location at (rack, column, level) would do, shown on the Add Location form as the user types.</summary>
public enum NewLocationStatus
{
    /// <summary>The code is free; a new location will be created.</summary>
    New,
    /// <summary>An active location with this code already exists in the rack.</summary>
    ExistsActive,
    /// <summary>An inactive location with this code exists in the rack; it can be reactivated instead of duplicated.</summary>
    ExistsInactive,
    /// <summary>The code is used by a location in another rack or warehouse.</summary>
    TakenElsewhere
}

public sealed record NewLocationPreview(
    string LocationCode,
    NewLocationStatus Status,
    int? ExistingPalletPositionId,
    bool WidensRack,
    int NextFreeColumn,
    int LocationTypeId,
    int LocationSubtypeId,
    int ZoneTypeId,
    int DistancePriority,
    int MaxPallets);

/// <summary>Previews a single new location for the Add Location form: the code it gets, whether it already exists,
/// whether the rack's range must widen, and the defaults taken from the rack and its location type.</summary>
[RequiresPermission(PermissionKeys.Inventory.ManageLocations)]
public sealed record GetNewLocationPreviewQuery(int RackId, int Column, int Level) : IRequest<NewLocationPreview>;

public sealed class GetNewLocationPreviewHandler(IApplicationDbContext db)
    : IRequestHandler<GetNewLocationPreviewQuery, NewLocationPreview>
{
    public async Task<NewLocationPreview> Handle(GetNewLocationPreviewQuery request, CancellationToken cancellationToken)
    {
        var rack = await NewLocationRules.LoadRackAsync(db, request.RackId, cancellationToken);
        return await NewLocationRules.PreviewAsync(db, rack, request.Column, request.Level, cancellationToken);
    }
}

/// <summary>
/// Adds one location to an existing rack or floor area (Location Master's Add Location). The code is built the same way as
/// rack generation ({RackName}-{Column:00}-{Level:00}). Empty optional fields take the rack's defaults: the type, subtype and
/// zone of its first location, the type's default pallets per location, and the rack's distance formula.
/// A column or level outside the rack's range widens the range, because editing a rack deletes locations outside it.
/// An inactive location with the same code is reactivated only when <see cref="ReactivateExisting"/> is set.
/// </summary>
[RequiresPermission(PermissionKeys.Inventory.ManageLocations)]
public sealed record CreatePalletPositionCommand(
    int RackId,
    int Column,
    int Level,
    string? FlatLabel = null,
    int? LocationTypeId = null,
    int? LocationSubtypeId = null,
    int? ZoneTypeId = null,
    int? DistancePriority = null,
    int? MaxPallets = null,
    bool IsActive = true,
    bool ReactivateExisting = false) : IRequest<CreatePalletPositionResult>;

public sealed record CreatePalletPositionResult(int PalletPositionId, string LocationCode, bool Reactivated, bool WidenedRack);

public sealed class CreatePalletPositionValidator : AbstractValidator<CreatePalletPositionCommand>
{
    public CreatePalletPositionValidator(IApplicationDbContext db)
    {
        RuleFor(x => x.RackId).GreaterThan(0);
        RuleFor(x => x.Column).InclusiveBetween(1, 9999);
        RuleFor(x => x.Level).InclusiveBetween(1, 20);
        RuleFor(x => x.FlatLabel).MaximumLength(20);
        RuleFor(x => x.DistancePriority).InclusiveBetween(1, 9999).When(x => x.DistancePriority.HasValue);
        RuleFor(x => x.MaxPallets).InclusiveBetween(1, 10).When(x => x.MaxPallets.HasValue);
        RuleFor(x => x.LocationTypeId)
            .MustAsync(async (id, ct) => await db.LocationTypes.AnyAsync(l => l.Id == id && l.Id != LocationTypeIds.Virtual, ct))
            .When(x => x.LocationTypeId.HasValue)
            .WithMessage("Location type is invalid.");
        RuleFor(x => x.LocationSubtypeId)
            .MustAsync(async (id, ct) => await db.LocationSubtypes.AnyAsync(s => s.Id == id, ct))
            .When(x => x.LocationSubtypeId.HasValue)
            .WithMessage("Location subtype is invalid.");
        RuleFor(x => x.ZoneTypeId)
            .MustAsync(async (id, ct) => await db.ZoneTypes.AnyAsync(z => z.Id == id, ct))
            .When(x => x.ZoneTypeId.HasValue)
            .WithMessage("Zone type is invalid.");
    }
}

public sealed class CreatePalletPositionHandler(
    IApplicationDbContext db,
    IWarehouseAccessService warehouseAccess,
    IDateTimeProvider clock,
    ICurrentUserService currentUser)
    : IRequestHandler<CreatePalletPositionCommand, CreatePalletPositionResult>
{
    public async Task<CreatePalletPositionResult> Handle(CreatePalletPositionCommand request, CancellationToken cancellationToken)
    {
        var rack = await NewLocationRules.LoadRackAsync(db, request.RackId, cancellationToken);
        if (!await warehouseAccess.HasAccessAsync(rack.WarehouseId, cancellationToken))
        {
            throw new ForbiddenAccessException("Warehouse is not assigned to you.");
        }

        var preview = await NewLocationRules.PreviewAsync(db, rack, request.Column, request.Level, cancellationToken);
        switch (preview.Status)
        {
            case NewLocationStatus.ExistsActive:
                throw new InvalidOperationException($"Location {preview.LocationCode} already exists.");
            case NewLocationStatus.TakenElsewhere:
                throw new InvalidOperationException($"Location code {preview.LocationCode} is already used by another rack. Use a different rack name, column or level.");
            case NewLocationStatus.ExistsInactive when !request.ReactivateExisting:
                throw new InvalidOperationException($"Location {preview.LocationCode} already exists but is inactive. Reactivate it instead of adding a duplicate.");
        }

        var widened = NewLocationRules.Widen(rack, request.Column, request.Level);
        var span = rack.Columns;
        var maxSpan = LocationTypeIds.MaxColumnsPerArea(request.LocationTypeId ?? preview.LocationTypeId);
        if (span > maxSpan || rack.Levels > 20)
        {
            throw new InvalidOperationException(
                $"Adding column {request.Column} / level {request.Level} would make {rack.Code} span {span} columns and {rack.Levels} levels; the limit is {maxSpan} columns and 20 levels. Create a new rack or floor area instead.");
        }

        var reactivated = preview.Status == NewLocationStatus.ExistsInactive;
        var position = reactivated
            ? rack.PalletPositions.Single(p => p.Id == preview.ExistingPalletPositionId)
            : new PalletPosition
            {
                Rack = rack,
                RackId = rack.Id,
                Column = request.Column,
                Level = request.Level,
                LocationCode = preview.LocationCode,
                CreatedAt = clock.UtcNow,
                CreatedByUserId = currentUser.UserId
            };

        position.FlatLabel = string.IsNullOrWhiteSpace(request.FlatLabel) ? position.FlatLabel : request.FlatLabel.Trim();
        position.LocationTypeId = request.LocationTypeId ?? preview.LocationTypeId;
        position.LocationSubtypeId = request.LocationSubtypeId ?? preview.LocationSubtypeId;
        position.ZoneTypeId = request.ZoneTypeId ?? preview.ZoneTypeId;
        position.DistancePriority = request.DistancePriority ?? preview.DistancePriority;
        position.MaxPallets = request.MaxPallets ?? preview.MaxPallets;
        position.IsActive = request.IsActive;

        if (!reactivated)
        {
            rack.PalletPositions.Add(position);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two people adding the same code at once: the unique index on LocationCode catches the second.
            throw new InvalidOperationException($"Location {preview.LocationCode} was just added by someone else. Refresh and try again.");
        }

        return new CreatePalletPositionResult(position.Id, position.LocationCode, reactivated, widened);
    }
}

internal static class NewLocationRules
{
    public static async Task<Rack> LoadRackAsync(IApplicationDbContext db, int rackId, CancellationToken ct)
    {
        // The warehouse query filter hides racks the user can't access, so they read as not found.
        var rack = await db.Racks
            .Include(r => r.PalletPositions)
            .FirstOrDefaultAsync(r => r.Id == rackId, ct)
            ?? throw new NotFoundException(nameof(Rack), rackId);

        if (rack.IsSystem)
        {
            throw new InvalidOperationException("Locations can't be added to the system overflow rack.");
        }

        if (!rack.IsActive)
        {
            throw new InvalidOperationException($"{rack.Code} is inactive. Activate it before adding locations.");
        }

        return rack;
    }

    public static async Task<NewLocationPreview> PreviewAsync(IApplicationDbContext db, Rack rack, int column, int level, CancellationToken ct)
    {
        var code = PalletPosition.BuildLocationCode((rack.Name ?? rack.Code).Trim(), column, level);
        var existing = rack.PalletPositions.FirstOrDefault(p => p.LocationCode == code)
            ?? rack.PalletPositions.FirstOrDefault(p => p.Column == column && p.Level == level);

        NewLocationStatus status;
        if (existing is not null)
        {
            status = existing.IsActive ? NewLocationStatus.ExistsActive : NewLocationStatus.ExistsInactive;
        }
        else
        {
            // Location codes are unique across all warehouses, including ones this user can't see.
            var takenElsewhere = await db.PalletPositions.IgnoreQueryFilters()
                .AnyAsync(p => p.LocationCode == code && p.RackId != rack.Id, ct);
            status = takenElsewhere ? NewLocationStatus.TakenElsewhere : NewLocationStatus.New;
        }

        // Defaults: the rack's first location carries the type / subtype / zone it was generated with.
        var template = rack.PalletPositions.OrderBy(p => p.Level).ThenBy(p => p.Column).FirstOrDefault();
        var typeId = template?.LocationTypeId ?? LocationTypeIds.Rack;
        var typeDefault = await db.LocationTypes.Where(t => t.Id == typeId).Select(t => t.DefaultMaxPallets).FirstOrDefaultAsync(ct);

        var toColumn = rack.FromColumn + rack.Columns - 1;
        var widens = column < rack.FromColumn || column > toColumn || level > rack.Levels;
        // Next free number on this level: after the rack's last active column, skipping codes held by any rack row with the
        // same name (rack name A can cover several rack codes, e.g. A for columns 1-10 and A1 for 11-51).
        var prefix = (rack.Name ?? rack.Code).Trim() + "-";
        var levelSuffix = $"-{level:00}";
        var takenColumns = (await db.PalletPositions.IgnoreQueryFilters()
                .Where(p => p.Level == level && p.LocationCode.StartsWith(prefix) && p.LocationCode.EndsWith(levelSuffix))
                .Select(p => p.Column)
                .ToListAsync(ct))
            .ToHashSet();
        var nextFree = rack.PalletPositions.Where(p => p.Level == level && p.IsActive).Select(p => p.Column).DefaultIfEmpty(rack.FromColumn - 1).Max() + 1;
        while (takenColumns.Contains(nextFree) && nextFree < 9999)
        {
            nextFree++;
        }

        return new NewLocationPreview(
            code,
            status,
            existing?.Id,
            widens,
            nextFree,
            typeId,
            template?.LocationSubtypeId ?? LocationSubtypeIds.Good,
            template?.ZoneTypeId ?? ZoneTypeIds.Reserve,
            Math.Clamp(((level - 1) * 10) + (rack.StartingDistancePriority + column - 1), 1, 9999),
            typeDefault ?? template?.MaxPallets ?? 1);
    }

    /// <summary>Stretches the rack's column / level range to include the new location. Returns true when it changed.</summary>
    public static bool Widen(Rack rack, int column, int level)
    {
        var toColumn = rack.FromColumn + rack.Columns - 1;
        var changed = false;
        if (column < rack.FromColumn)
        {
            rack.FromColumn = column;
            changed = true;
        }

        if (column > toColumn)
        {
            toColumn = column;
            changed = true;
        }

        rack.Columns = toColumn - rack.FromColumn + 1;
        if (level > rack.Levels)
        {
            rack.Levels = level;
            changed = true;
        }

        return changed;
    }
}
