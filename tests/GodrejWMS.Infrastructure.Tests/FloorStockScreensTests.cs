using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Inward.Queries;
using GodrejWMS.Application.Features.Pullout.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>
/// Floor storage on the screens that move stock by hand (step 4): change put-away location / rack, change options, confirmation,
/// pullout relocation suggestions and inventory moves. A floor location takes several materials, counted by pallet (boxes waiting
/// to be picked included); a rack still takes one. A storage rule (here the highest rack level) blocks a manual choice unless the
/// user may override it (supervisors).
/// Layout: rack A (1 column x 4 levels, 1 pallet each) and floor area FL (2 locations, 3 pallets each).
/// Material A: 40 per pallet, put away 20 boxes at A-01-01. Material B: 30 per pallet everywhere.
/// </summary>
public class FloorStockScreensTests
{
    private const int Pkm = 202611;

    private sealed record World(AppDbContext Db, Material A, Material B, InwardTransaction Grn, InwardPutaway Putaway)
    {
        public PalletPosition At(string code) => Db.PalletPositions.Single(p => p.LocationCode == code);

        public async Task Stock(Material material, string code, decimal boxes)
        {
            Db.StockBatches.Add(new StockBatch { MaterialId = material.Id, PalletPositionId = At(code).Id, MfgMonth = Pkm, QuantityBoxes = boxes });
            await Db.SaveChangesAsync();
        }

        public Task<GodrejWMS.Application.Features.Inward.Dtos.InwardResultDto> MoveTo(string code, IPermissionService? permissions = null) =>
            new ChangeInwardPutawayLocationHandler(Db, permissions).Handle(
                new ChangeInwardPutawayLocationCommand(Putaway.Id, At(code).Id, "Floor test"), CancellationToken.None);
    }

    private static async Task<World> SeedAsync(int? maxRackLevelOfA = null)
    {
        var db = TestDbContextFactory.Create();
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GCPL", Name = "GCPL" });
        db.LocationTypes.AddRange(
            new LocationType { Id = LocationTypeIds.Rack, Code = "Rack", DisplayName = "Rack", AllowPkmMixing = false, AutoPutaway = true },
            new LocationType
            {
                Id = LocationTypeIds.Floor, Code = "Floor", DisplayName = "Floor", AllowMixedMaterials = true, AllowPkmMixing = true, AutoPutaway = true, DefaultMaxPallets = 3
            });

        var rack = new Rack { Code = "A", Name = "A", Columns = 1, Levels = 4, WarehouseId = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var level = 1; level <= 4; level++)
        {
            rack.PalletPositions.Add(new PalletPosition { Column = 1, Level = level, LocationCode = $"A-01-{level:00}", MaxPallets = 1, LocationTypeId = LocationTypeIds.Rack });
        }

        var floor = new Rack { Code = "FL", Name = "FL", Columns = 2, Levels = 1, WarehouseId = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var column = 1; column <= 2; column++)
        {
            floor.PalletPositions.Add(new PalletPosition { Column = column, Level = 1, LocationCode = $"FL-{column:00}-01", MaxPallets = 3, LocationTypeId = LocationTypeIds.Floor });
        }

        var a = NewMaterial(50000001, 40);
        a.MaxRackLevel = maxRackLevelOfA;
        var b = NewMaterial(50000002, 30);
        db.AddRange(rack, floor, a, b);
        await db.SaveChangesAsync();

        var grn = new InwardTransaction { WarehouseId = 1, ReferenceNumber = "GRN-FLOOR-1" };
        var line = new InwardTransactionLine
        {
            InwardTransaction = grn, MaterialId = a.Id, MfgMonth = Pkm, RequestedQuantityBoxes = 20, AllocatedQuantityBoxes = 20, Status = AllocationStatus.Fulfilled
        };
        var putaway = new InwardPutaway { InwardTransactionLine = line, PalletPositionId = rack.PalletPositions.First().Id, QuantityBoxes = 20, AllocationReason = "seed" };
        line.Putaways.Add(putaway);
        grn.Lines.Add(line);
        db.InwardTransactions.Add(grn);
        await db.SaveChangesAsync();
        return new World(db, a, b, grn, putaway);
    }

    private static Material NewMaterial(long number, int palletSize) => new()
    {
        MaterialNumber = number, Description = $"M{number}", DesignType = "D", PackSize = 24, GrossWeightKg = 0.5m, LengthMm = 100,
        WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = palletSize, SeasonId = SeasonIds.Rainy
    };

    [Fact]
    public async Task ChangeLocation_FloorBesideAnotherMaterial_IsAllowed_RackStillIsNot()
    {
        var w = await SeedAsync();
        await w.Stock(w.B, "FL-01-01", 30);
        await w.Stock(w.B, "A-01-02", 10);

        var rack = await Assert.ThrowsAsync<InvalidOperationException>(() => w.MoveTo("A-01-02"));
        Assert.Contains("different material", rack.Message);

        await w.MoveTo("FL-01-01");
        Assert.Equal(w.At("FL-01-01").Id, w.Db.InwardPutaways.Single().PalletPositionId);
    }

    [Fact]
    public async Task ChangeLocation_FloorWithAllPalletsTaken_IsRefused_CountingBoxesWaitingToBePicked()
    {
        var w = await SeedAsync();
        await w.Stock(w.B, "FL-01-01", 60); // 2 pallets in the books ...
        AddOpenPick(w, w.B, "FL-01-01", 30); // ... and a third still waiting to be picked
        await w.Db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => w.MoveTo("FL-01-01"));
        Assert.Contains("free capacity", error.Message);
    }

    [Fact]
    public async Task ChangeLocation_AboveTheHighestLevel_BlockedForPicker_AllowedForSupervisor()
    {
        var w = await SeedAsync(maxRackLevelOfA: 2);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => w.MoveTo("A-01-03", new Perms()));
        Assert.Contains("A supervisor can override this.", error.Message);

        await w.MoveTo("A-01-03", new Perms(PermissionKeys.Inward.OverrideGroundFloor));
        Assert.Equal(w.At("A-01-03").Id, w.Db.InwardPutaways.Single().PalletPositionId);
    }

    [Fact]
    public async Task ChangeRack_ToAFloorArea_SharesALocationWithAnotherMaterial()
    {
        var w = await SeedAsync();
        await w.Stock(w.B, "FL-01-01", 30);

        await new ChangeInwardPutawayRackHandler(w.Db).Handle(new ChangeInwardPutawayRackCommand([w.Putaway.Id], "FL", "Floor test"), CancellationToken.None);

        Assert.Equal(w.At("FL-01-01").Id, w.Db.InwardPutaways.Single().PalletPositionId);
    }

    [Fact]
    public async Task ChangeRack_KeepsTheHighestLevel_UnlessTheUserMayOverride()
    {
        var w = await SeedAsync(maxRackLevelOfA: 1);
        await w.Stock(w.B, "A-01-01", 10); // the only allowed level holds another material
        w.Putaway.PalletPositionId = w.At("FL-01-01").Id;
        await w.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ChangeInwardPutawayRackHandler(w.Db, new Perms()).Handle(new ChangeInwardPutawayRackCommand([w.Putaway.Id], "A", "Test"), CancellationToken.None));

        await new ChangeInwardPutawayRackHandler(w.Db, new Perms(PermissionKeys.Inward.OverrideGroundFloor))
            .Handle(new ChangeInwardPutawayRackCommand([w.Putaway.Id], "A", "Test"), CancellationToken.None);
        Assert.Equal(w.At("A-01-02").Id, w.Db.InwardPutaways.Single().PalletPositionId);
    }

    [Fact]
    public async Task ChangeOptions_OfferSharedFloorLocations_AndHideForbiddenLevels()
    {
        var w = await SeedAsync(maxRackLevelOfA: 2);
        await w.Stock(w.B, "FL-01-01", 30);

        w.Db.LocationSubtypes.Add(new LocationSubtype { Id = LocationSubtypeIds.Good, Code = "GOOD", DisplayName = "Good" });
        w.Db.ZoneTypes.Add(new ZoneType { Id = ZoneTypeIds.Reserve, Code = "Reserve", DisplayName = "Reserve" });
        await w.Db.SaveChangesAsync();

        var options = await new GetInwardPalletChangeOptionsHandler(w.Db).Handle(new GetInwardPalletChangeOptionsQuery(w.Putaway.Id), CancellationToken.None);

        var shared = options.Single(o => o.LocationCode == "FL-01-01");
        Assert.Equal(80, shared.FreeBoxes); // 2 free pallets x 40 (no floor size set, so the Material Master size)
        Assert.Equal(("Floor", 3, (int?)1), (shared.LocationTypeName, shared.MaxPallets, shared.PalletsUsed)); // the mobile app shows "2 of 3 pallets free"
        Assert.Null(options.Single(o => o.LocationCode == "A-01-02").PalletsUsed); // racks are not counted by pallet
        Assert.Contains(options, o => o.LocationCode == "A-01-02");
        Assert.DoesNotContain(options, o => o.LocationCode is "A-01-03" or "A-01-04");
    }

    [Fact]
    public async Task Confirm_OnAFloorLocationBesideAnotherMaterial_PostsTheStock()
    {
        var w = await SeedAsync();
        await w.Stock(w.B, "FL-01-01", 30);
        w.Putaway.PalletPositionId = w.At("FL-01-01").Id;
        await w.Db.SaveChangesAsync();

        await new ConfirmInwardPutawayHandler(w.Db, TestServices.Posting(w.Db), new SvcClock(), new SvcUser(), new AllowAllPermissions())
            .Handle(new ConfirmInwardPutawayCommand(w.Grn.ReferenceNumber), CancellationToken.None);

        Assert.Equal(20, w.Db.StockBatches.Single(b => b.MaterialId == w.A.Id).QuantityBoxes);
    }

    [Fact]
    public async Task RelocationSuggestions_OfferASharedFloorPallet_AndSkipForbiddenLevels()
    {
        var w = await SeedAsync();
        w.B.MaxRackLevel = 2;
        await w.Db.SaveChangesAsync();
        await w.Stock(w.A, "FL-01-01", 40);
        var pick = AddOpenPick(w, w.B, "A-01-01", 10);
        await w.Db.SaveChangesAsync();

        var suggestions = await new GetRelocationSuggestionsHandler(w.Db).Handle(new GetRelocationSuggestionsQuery(pick.Id, 30, Take: 20), CancellationToken.None);

        var shared = suggestions.Single(s => s.LocationCode == "FL-01-01");
        Assert.StartsWith("Free pallet in a shared floor location", shared.Reason);
        Assert.Equal(("Floor", 3, (int?)1), (shared.LocationTypeName, shared.MaxPallets, shared.PalletsUsed));
        Assert.Contains(suggestions, s => s.LocationCode == "A-01-02");
        Assert.DoesNotContain(suggestions, s => s.LocationCode is "A-01-03" or "A-01-04");
    }

    [Fact]
    public async Task InventoryMove_AboveTheHighestLevel_BlockedForPicker_AllowedForSupervisor()
    {
        var w = await SeedAsync(maxRackLevelOfA: 2);
        await w.Stock(w.A, "A-01-01", 20);
        var request = new InventoryMovementLineRequest(w.A.Id, Pkm, w.At("A-01-01").Id, w.At("A-01-04").Id, 5);

        var picker = await new InventoryMovementService(w.Db, new SvcClock(), new SvcUser(), TestServices.Posting(w.Db), new Perms()).ValidateAsync(request);
        var supervisor = await new InventoryMovementService(w.Db, new SvcClock(), new SvcUser(), TestServices.Posting(w.Db),
            new Perms(PermissionKeys.Inward.OverrideGroundFloor)).ValidateAsync(request);

        Assert.Contains("A supervisor can override this.", picker);
        Assert.Null(supervisor);
    }

    private static Task<PickerPlaceInwardPutawayResult> PickerPlaceWithReason(World w, string code, decimal boxes, string reason, params string[] permissions) =>
        new PickerPlaceInwardPutawayHandler(w.Db, TestServices.Posting(w.Db), TestServices.Git(w.Db), TestServices.Uow(w.Db),
                new Perms([PermissionKeys.Inward.AssignPkm, .. permissions]), new SvcUser(), new SvcClock())
            .Handle(new PickerPlaceInwardPutawayCommand(w.Putaway.Id, boxes, null, w.At(code).Id, null, OverrideReason: reason), CancellationToken.None);

    private static Task<PickerPlaceInwardPutawayResult> PickerPlace(World w, string code, decimal boxes, params string[] permissions) =>
        new PickerPlaceInwardPutawayHandler(w.Db, TestServices.Posting(w.Db), TestServices.Git(w.Db), TestServices.Uow(w.Db),
                new Perms([PermissionKeys.Inward.AssignPkm, .. permissions]), new SvcUser(), new SvcClock())
            .Handle(new PickerPlaceInwardPutawayCommand(w.Putaway.Id, boxes, null, w.At(code).Id, null), CancellationToken.None);

    [Fact]
    public async Task PickerPlace_OnAFloorLocationBesideAnotherMaterial_SavesWithoutAWarning()
    {
        var w = await SeedAsync();
        await w.Stock(w.B, "FL-01-01", 30);

        var result = await PickerPlace(w, "FL-01-01", 20);

        Assert.True(result.Saved, result.Warning);
        Assert.Equal(20, w.Db.StockBatches.Single(b => b.MaterialId == w.A.Id).QuantityBoxes);
    }

    [Fact]
    public async Task PickerPlace_OnAFullFloorLocation_WarnsFirst()
    {
        var w = await SeedAsync();
        await w.Stock(w.B, "FL-01-01", 90); // all 3 pallets of 30

        var result = await PickerPlace(w, "FL-01-01", 20);

        Assert.False(result.Saved);
        Assert.Contains("room for 0 more box(es)", result.Warning);
        Assert.Contains("4 pallet(s) of its 3", result.Warning);
    }

    [Fact]
    public async Task PickerPlace_AboveTheHighestLevel_BlockedForPicker_AllowedForSupervisor()
    {
        var w = await SeedAsync(maxRackLevelOfA: 2);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PickerPlace(w, "A-01-03", 20));
        Assert.Contains("A supervisor can override this.", error.Message);

        // The supervisor is asked for a reason first; nothing is saved without one.
        var asked = await PickerPlace(w, "A-01-03", 20, PermissionKeys.Inward.OverrideGroundFloor);
        Assert.False(asked.Saved);
        Assert.True(asked.NeedsReason);
        Assert.Contains("Enter a reason", asked.Warning);
        Assert.NotEqual(w.At("A-01-03").Id, w.Db.InwardPutaways.Single().PalletPositionId);

        var blank = await PickerPlaceWithReason(w, "A-01-03", 20, "   ", PermissionKeys.Inward.OverrideGroundFloor);
        Assert.True(blank.NeedsReason);

        var result = await PickerPlaceWithReason(w, "A-01-03", 20, "Only free spot near the dock", PermissionKeys.Inward.OverrideGroundFloor);
        Assert.True(result.Saved, result.Warning);
        var putaway = w.Db.InwardPutaways.Single();
        Assert.Equal(w.At("A-01-03").Id, putaway.PalletPositionId);
        Assert.Equal("Storage rule overridden: Only free spot near the dock", putaway.OverrideReason);
    }

    private static PulloutPick AddOpenPick(World w, Material material, string code, decimal boxes)
    {
        var pullout = new PulloutTransaction { WarehouseId = 1, ReferenceNumber = $"PO-{code}-{material.Id}", IsConfirmed = true, UploadHash = "hash" };
        var line = new PulloutTransactionLine { PulloutTransaction = pullout, MaterialId = material.Id, RequestedQuantityBoxes = boxes };
        var pick = new PulloutPick { PalletPositionId = w.At(code).Id, MfgMonth = Pkm, QuantityBoxes = boxes };
        line.Picks.Add(pick);
        w.Db.PulloutTransactions.Add(pullout);
        w.Db.PulloutTransactionLines.Add(line);
        return pick;
    }

    private sealed class Perms(params string[] granted) : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(granted.Contains(permissionKey));
    }
}
