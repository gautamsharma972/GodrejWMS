using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Features.Pullout.BrandPickers;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Application.Features.Pullout.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

public class ConsolidatedPickListTests
{
    private sealed class Permissions(params string[] granted) : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(granted.Contains(permissionKey));
    }

    private static readonly Permissions Picker = new(PermissionKeys.Pullout.Pick);

    private sealed record Seed(Material First, Material Second, List<PalletPosition> Positions);

    private static async Task<Seed> SeedAsync(AppDbContext db)
    {
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GDR1", Name = "Godrej 1" });
        var rack = new Rack { WarehouseId = 1, Code = "A", Columns = 3, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var c = 1; c <= 3; c++)
        {
            rack.PalletPositions.Add(new PalletPosition { Column = c, Level = 1, LocationCode = $"A-{c:00}-01", MaxPallets = 1 });
        }

        db.Racks.Add(rack);
        Material New(long number, string brand, string aop) => new()
        {
            MaterialNumber = number, Description = $"Material {number}", DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 50, SeasonId = SeasonIds.Rainy,
            Brand = new Brand { Code = brand }, AopDescription = new AopDescription { Code = aop }
        };
        var first = New(40000001, "EPHC", "HIT CHALK");
        var second = New(40000002, "AER", "AIR CARE");
        db.Materials.AddRange(first, second);
        await db.SaveChangesAsync();
        return new Seed(first, second, rack.PalletPositions.OrderBy(p => p.Column).ToList());
    }

    private static async Task<PulloutTransaction> OrderAsync(
        AppDbContext db, string reference, string? vehicle, string? destination, Material material, PalletPosition position, decimal boxes,
        int warehouseId = 1, bool posted = true)
    {
        var order = new PulloutTransaction
        {
            ReferenceNumber = reference, WarehouseId = warehouseId, VehicleNumber = vehicle, IsConfirmed = posted,
            UploadHash = posted ? reference : null,
            Lines =
            {
                new PulloutTransactionLine
                {
                    MaterialId = material.Id, PlantName = destination, RequestedQuantityBoxes = boxes, PickedQuantityBoxes = boxes,
                    Picks = { new PulloutPick { PalletPositionId = position.Id, MfgMonth = 202610, QuantityBoxes = boxes } }
                }
            }
        };
        db.PulloutTransactions.Add(order);
        await db.SaveChangesAsync();
        return order;
    }

    private static Task<ConsolidatedPickListDto> ListAsync(AppDbContext db) =>
        new GetConsolidatedPickListHandler(db, Picker, new SvcUser()).Handle(new GetConsolidatedPickListQuery(), default);

    private static Task<ConsolidatedPickCardsDto> CardsAsync(AppDbContext db, Material material) =>
        new GetConsolidatedPickCardsHandler(db, Picker, new SvcUser())
            .Handle(new GetConsolidatedPickCardsQuery(material.AopDescriptionId), default);

    [Fact]
    public async Task HeaderTotals_AreTheSameByAopCodeAndByRack_ThoughEachHidesItsOwnFinishedGroups()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var rackB = new Rack { WarehouseId = 1, Code = "B", Columns = 1, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        rackB.PalletPositions.Add(new PalletPosition { Column = 1, Level = 1, LocationCode = "B-01-01", MaxPallets = 1 });
        db.Racks.Add(rackB);
        await db.SaveChangesAsync();

        var hitDone = await OrderAsync(db, "PICK-1", "MH12", "Pune", seed.First, seed.Positions[0], 10);        // HIT CHALK, rack A, picked
        await OrderAsync(db, "PICK-2", "MH12", "Pune", seed.Second, seed.Positions[1], 5);                    // AIR CARE, rack A, open
        var airDone = await OrderAsync(db, "PICK-3", "MH12", "Pune", seed.Second, rackB.PalletPositions.First(), 8); // AIR CARE, rack B, picked
        foreach (var pick in hitDone.Lines.Concat(airDone.Lines).SelectMany(l => l.Picks)) pick.PickedAt = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);
        await db.SaveChangesAsync();

        var byAop = await ListAsync(db);
        var byRack = await new GetConsolidatedRackListHandler(db, Picker, new SvcUser()).Handle(new GetConsolidatedRackListQuery(), default);

        // Each view still hides what it has finished: HIT CHALK by AOP code, rack B by rack...
        Assert.Equal(["AIR CARE"], byAop.Groups.Select(g => g.AopCode));
        Assert.Equal(["A"], byRack.Racks.Select(r => r.RackCode));
        // ...but both headers count every pick, so they agree.
        Assert.Equal((23m, 18m, 78, 3), (byAop.TotalBoxes, byAop.DoneBoxes, byAop.PercentDone, byAop.OrderCount));
        Assert.Equal((23m, 18m, 78, 3), (byRack.TotalBoxes, byRack.DoneBoxes, byRack.PercentDone, byRack.OrderCount));
    }

    [Fact]
    public async Task GroupsByAop_AndAddsTheSameCellOfSeveralPulloutsIntoOneCard()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        await OrderAsync(db, "PICK-1", "MH12", "Pune", seed.First, seed.Positions[0], 10);
        await OrderAsync(db, "PICK-2", "mh12 ", "Pune", seed.First, seed.Positions[0], 5);
        await OrderAsync(db, "PICK-3", "MH14", "Pune", seed.First, seed.Positions[1], 7);
        await OrderAsync(db, "PICK-4", "MH14", "Pune", seed.Second, seed.Positions[2], 3);

        var list = await ListAsync(db);

        Assert.Equal(25, list.TotalBoxes);
        Assert.Equal(4, list.OrderCount);
        Assert.Equal(["AIR CARE", "HIT CHALK"], list.Groups.Select(g => g.AopCode));
        var group = list.Groups[1];
        Assert.Equal(("HIT CHALK", 22m, 2, 2), (group.AopCode, group.TotalBoxes, group.LocationCount, group.VehicleCount));

        var cards = (await CardsAsync(db, seed.First)).Cards;
        Assert.Equal(["A-01-01", "A-02-01"], cards.Select(c => c.LocationCode));
        Assert.Equal(15, cards[0].Boxes);
        var vehicle = Assert.Single(cards[0].Vehicles);
        Assert.Equal(("Vehicle", 15m), (vehicle.Kind, vehicle.Boxes));
        Assert.Equal(["Pune"], vehicle.Destinations);                  // the same destination on two pullouts is named once
        Assert.Equal(["PICK-1", "PICK-2"], vehicle.References.Select(r => r.ReferenceNumber));
        Assert.Null(cards[0].WarehouseCode);
    }

    [Fact]
    public async Task ByRack_GroupsOpenPicksPerRack_AndWalksColumnByColumnSkippingWhatIsDone()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var rackB = new Rack { WarehouseId = 1, Code = "B", Columns = 3, Levels = 2, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        foreach (var (column, level) in new[] { (2, 1), (1, 2), (1, 1), (3, 1) })
        {
            rackB.PalletPositions.Add(new PalletPosition { Column = column, Level = level, LocationCode = $"B-{column:00}-{level:00}", MaxPallets = 1 });
        }

        db.Racks.Add(rackB);
        await db.SaveChangesAsync();
        PalletPosition At(string code) => rackB.PalletPositions.Single(p => p.LocationCode == code);

        await OrderAsync(db, "PICK-1", "MH12", "Pune", seed.First, seed.Positions[0], 4);              // rack A
        await OrderAsync(db, "PICK-2", "MH12", "Pune", seed.First, At("B-02-01"), 5);
        await OrderAsync(db, "PICK-3", "MH14", "Pune", seed.Second, At("B-01-02"), 6);
        await OrderAsync(db, "PICK-4", "MH14", "Pune", seed.First, At("B-01-01"), 7);
        var finished = await OrderAsync(db, "PICK-5", "MH15", "Pune", seed.First, At("B-03-01"), 8);
        db.PulloutPicks.Single(p => p.PulloutTransactionLine.PulloutTransactionId == finished.Id).PickedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        var racks = await new GetConsolidatedRackListHandler(db, Picker, new SvcUser()).Handle(new GetConsolidatedRackListQuery(), default);
        Assert.Equal(["A", "B"], racks.Racks.Select(r => r.RackCode));
        Assert.Equal(("A-01-01", "A-03-01"), (racks.Racks[0].FromLocation, racks.Racks[0].ToLocation));   // the whole rack, not only what is open
        var b = racks.Racks[1];
        Assert.Equal(("B-01-01", "B-03-01"), (b.FromLocation, b.ToLocation));
        Assert.Equal((26m, 8m, 4), (b.TotalBoxes, b.DoneBoxes, b.LocationCount));      // the finished pick still counts towards progress

        var cards = await new GetConsolidatedPickCardsHandler(db, Picker, new SvcUser()).Handle(new GetConsolidatedPickCardsQuery(null, null, "b"), default);
        Assert.Equal("B", cards.AopCode);
        Assert.Equal(["B-01-01", "B-01-02", "B-02-01"], cards.Cards.Select(c => c.LocationCode));   // column by column, then level; the finished location is not walked to
        Assert.Equal(26m, cards.TotalBoxes);
    }

    [Fact]
    public async Task AFinishedMaterialLeavesItsAopCode_WhileTheAopCodeKeepsCountingIt()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        seed.Second.AopDescriptionId = seed.First.AopDescriptionId;
        seed.Second.AopDescription = seed.First.AopDescription;
        await db.SaveChangesAsync();
        var finished = await OrderAsync(db, "PICK-1", "V1", null, seed.First, seed.Positions[0], 30);
        finished.Lines.Single().Picks.Single().PickedAt = DateTimeOffset.UtcNow;
        await OrderAsync(db, "PICK-2", "V2", null, seed.Second, seed.Positions[1], 10);
        await db.SaveChangesAsync();

        var group = Assert.Single((await ListAsync(db)).Groups);
        Assert.Equal((40m, 30m, 75), (group.TotalBoxes, group.DoneBoxes, group.PercentDone));   // the finished material still counts here
        var cards = await CardsAsync(db, seed.First);
        Assert.Equal((40m, 30m, 75), (cards.TotalBoxes, cards.DoneBoxes, cards.PercentDone));
        var card = Assert.Single(cards.Cards);                                                   // but only the open material is listed
        Assert.Equal(40000002L, card.MaterialNumber);
    }

    [Fact]
    public async Task BrandsSharingAnAopCode_AreOneGroupWithAllTheirMaterials()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        seed.Second.AopDescriptionId = seed.First.AopDescriptionId;   // two brands, one AOP code
        seed.Second.AopDescription = seed.First.AopDescription;
        await db.SaveChangesAsync();
        await OrderAsync(db, "PICK-1", "V1", null, seed.First, seed.Positions[0], 4);
        await OrderAsync(db, "PICK-2", "V2", null, seed.Second, seed.Positions[1], 6);

        var group = Assert.Single((await ListAsync(db)).Groups);

        Assert.Equal(("HIT CHALK", 10m, 2, 2), (group.AopCode, group.TotalBoxes, group.LocationCount, group.VehicleCount));
        Assert.Equal([40000001L, 40000002L], (await CardsAsync(db, seed.First)).Cards.Select(c => c.MaterialNumber));
    }

    [Fact]
    public async Task EmptyVehicle_ShowsTheDestination_AndTheReferenceOnlyWhenBothAreEmpty()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        await OrderAsync(db, "PICK-1", "MH12", "Pune", seed.First, seed.Positions[0], 1);
        await OrderAsync(db, "PICK-2", "", "Nagpur", seed.First, seed.Positions[0], 2);
        await OrderAsync(db, "PICK-3", null, "Nagpur", seed.First, seed.Positions[0], 3);
        await OrderAsync(db, "PICK-4", " ", "", seed.First, seed.Positions[0], 4);
        // A line without a destination takes the one entered on another line of its pullout.
        var order = await OrderAsync(db, "PICK-5", null, null, seed.First, seed.Positions[0], 5);
        db.PulloutTransactionLines.Add(new PulloutTransactionLine
        {
            PulloutTransactionId = order.Id, MaterialId = seed.Second.Id, PlantName = "Nashik"
        });
        await db.SaveChangesAsync();

        var vehicles = Assert.Single((await CardsAsync(db, seed.First)).Cards).Vehicles;

        Assert.Equal(
            [("MH12", "Vehicle", 1m), ("Nagpur", "Destination", 5m), ("Nashik", "Destination", 5m), ("PICK-4", "Reference", 4m)],
            vehicles.Select(v => (v.Name, v.Kind, v.Boxes)));
        Assert.Equal(["Pune"], vehicles[0].Destinations);              // a vehicle also says where it goes
        Assert.All(vehicles.Skip(1), v => Assert.Empty(v.Destinations)); // the others already are the destination or reference
    }

    [Fact]
    public async Task CountsSubmittedPicksAsDone_LeavesOutRejectedAndConfirmed_AndKeepsOlderSavedDrafts()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var submitted = await OrderAsync(db, "PICK-1", "V1", null, seed.First, seed.Positions[0], 1);
        submitted.Lines.Single().Picks.Single().PickedAt = DateTimeOffset.UtcNow;
        (await OrderAsync(db, "PICK-2", "V2", null, seed.First, seed.Positions[0], 2)).IsRejected = true;
        (await OrderAsync(db, "PICK-3", "V3", null, seed.First, seed.Positions[0], 4)).ConfirmedAt = DateTimeOffset.UtcNow;
        await OrderAsync(db, "PICK-4", "V4", null, seed.First, seed.Positions[0], 8, posted: false);
        await OrderAsync(db, "PICK-5", "V5", null, seed.First, seed.Positions[0], 16);
        await db.SaveChangesAsync();

        var list = await ListAsync(db);
        Assert.Equal((25m, 1m, 4), (list.TotalBoxes, list.DoneBoxes, list.PercentDone));   // 1 of 25 boxes done; rejected and confirmed are out
    }

    [Fact]
    public async Task ProgressIsTheSubmittedShareOfTheBoxes_PerAopCodeAndPerCard_AndFullOnlyWhenEverythingIsDone()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var first = await OrderAsync(db, "PICK-1", "V1", null, seed.First, seed.Positions[0], 10);
        await OrderAsync(db, "PICK-2", "V2", null, seed.First, seed.Positions[0], 30);
        await OrderAsync(db, "PICK-3", "V3", null, seed.First, seed.Positions[1], 60);

        var before = await ListAsync(db);
        Assert.Equal((100m, 0m, 0), (before.TotalBoxes, before.DoneBoxes, before.PercentDone));

        first.Lines.Single().Picks.Single().PickedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        var group = Assert.Single((await ListAsync(db)).Groups);
        Assert.Equal((100m, 10m, 10), (group.TotalBoxes, group.DoneBoxes, group.PercentDone));
        var cards = (await CardsAsync(db, seed.First)).Cards;
        Assert.Equal((40m, 10m), (cards[0].Boxes, cards[0].DoneBoxes));                    // A-01-01: one of its two picks is done
        Assert.Equal((60m, 0m), (cards[1].Boxes, cards[1].DoneBoxes));

        foreach (var pick in db.PulloutPicks.Where(p => p.PickedAt == null)) pick.PickedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        // Everything is done: nothing is left to show.
        var finished = await ListAsync(db);
        Assert.Empty(finished.Groups);
        // The header still counts the finished picks (the screens show their empty state instead of it).
        Assert.Equal((100m, 100m, 100), (finished.TotalBoxes, finished.DoneBoxes, finished.PercentDone));
        Assert.Empty((await CardsAsync(db, seed.First)).Cards);
    }

    [Fact]
    public async Task VehicleNote_IsUsedUpByPicksThePickerAlreadyConfirmedAtTheSameCell()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var submit = new PostingSubmitInwardHandler(
            db, TestServices.Placement(db, new PalletAllocationService(db, new SvcClock())), TestServices.Uow(db), new SvcClock(), new SvcUser());
        await submit.Handle(new SubmitInwardCommand([new SubmitInwardLine(40000001, 30, "OCT|2026")], WarehouseId: 1), default);
        await new PostingSubmitPulloutHandler(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser())
            .Handle(new SubmitPulloutCommand([new SubmitPulloutLine(40000001, 20)], WarehouseId: 1), default);

        // 10 reserved boxes; the order's 20 boxes at the cell are two picks of 10, the first already confirmed.
        var reservation = db.InwardPutaways.Single(p => p.ExcludedLocation == "PICK-RESERVED");
        reservation.QuantityBoxes = 10;
        var pick = db.PulloutPicks.Single();
        pick.QuantityBoxes = 10;
        pick.PickedAt = DateTimeOffset.UtcNow;
        db.PulloutPicks.Add(new GodrejWMS.Domain.Entities.PulloutPick
        {
            PulloutTransactionLineId = pick.PulloutTransactionLineId, PalletPositionId = pick.PalletPositionId, MfgMonth = pick.MfgMonth, QuantityBoxes = 10
        });
        await db.SaveChangesAsync();

        var card = Assert.Single((await CardsAsync(db, seed.First)).Cards);
        Assert.Equal(0, card.OnVehicleBoxes);
    }

    [Fact]
    public async Task SubmittingAPick_IncludingASkip_RemovesIt_AndNothingElseChanges_AndShowsTheVehicleNote()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var submit = new PostingSubmitInwardHandler(
            db, TestServices.Placement(db, new PalletAllocationService(db, new SvcClock())), TestServices.Uow(db), new SvcClock(), new SvcUser());
        await submit.Handle(new SubmitInwardCommand([new SubmitInwardLine(40000001, 30, "OCT|2026")], WarehouseId: 1), default);
        await new PostingSubmitPulloutHandler(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser())
            .Handle(new SubmitPulloutCommand([new SubmitPulloutLine(40000001, 20)], WarehouseId: 1), default);
        var ledger = await db.StockLedgerEntries.CountAsync();
        var stock = db.StockBatches.AsNoTracking().Sum(b => b.QuantityBoxes);

        var card = Assert.Single((await CardsAsync(db, seed.First)).Cards);
        Assert.Equal(20, card.Boxes);
        Assert.Equal(20, card.OnVehicleBoxes); // the put-away was never submitted

        // Reading changes nothing.
        Assert.Equal(ledger, await db.StockLedgerEntries.CountAsync());
        Assert.Equal(stock, db.StockBatches.AsNoTracking().Sum(b => b.QuantityBoxes));

        var pick = db.PulloutPicks.AsNoTracking().Single();
        await new ConfirmPulloutPickHandler(db, TestServices.Posting(db), Picker, new SvcClock(), new SvcUser()).Handle(new ConfirmPulloutPickCommand(pick.Id, 0), default);

        // A skipped pick is dealt with: with nothing left to pick, the AOP code leaves the list.
        Assert.Empty((await ListAsync(db)).Groups);
        Assert.Empty((await CardsAsync(db, seed.First)).Cards);
    }

    [Fact]
    public async Task ShowsOnlyTheUsersWarehouses_AndNamesThemWhenThereAreSeveral()
    {
        var name = Guid.NewGuid().ToString();
        Seed seed;
        await using (var admin = TestDbContextFactory.CreateAs(name, "boss", "Superadmin"))
        {
            seed = await SeedAsync(admin);
            admin.Warehouses.Add(new Warehouse { Id = 2, Code = "GDR2", Name = "Godrej 2" });
            var other = new Rack { WarehouseId = 2, Code = "A", Columns = 1, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
            other.PalletPositions.Add(new PalletPosition { Column = 1, Level = 1, LocationCode = "A-01-01", MaxPallets = 1 });
            admin.Racks.Add(other);
            admin.UserWarehouses.Add(new UserWarehouse { UserId = "w1-picker", WarehouseId = 1 });
            await admin.SaveChangesAsync();
            await OrderAsync(admin, "PICK-1", "V1", null, seed.First, seed.Positions[0], 1);
            await OrderAsync(admin, "PICK-2", "V2", null, seed.First, other.PalletPositions.Single(), 2, warehouseId: 2);

            var all = (await CardsAsync(admin, seed.First)).Cards;
            Assert.Equal(["GDR1", "GDR2"], all.Select(c => c.WarehouseCode));
        }

        await using var db = TestDbContextFactory.CreateAs(name, "w1-picker", "Pickers");
        Assert.Equal(1, (await ListAsync(db)).TotalBoxes);
        Assert.Equal(1, Assert.Single((await CardsAsync(db, seed.First)).Cards).Boxes);
    }

    [Fact]
    public async Task NeedsThePickOrConfirmPermission()
    {
        using var db = TestDbContextFactory.Create();
        await SeedAsync(db);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new GetConsolidatedPickListHandler(db, new Permissions(PermissionKeys.Pullout.View), new SvcUser()).Handle(new GetConsolidatedPickListQuery(), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new GetConsolidatedPickCardsHandler(db, new Permissions(), new SvcUser()).Handle(new GetConsolidatedPickCardsQuery((int?)null), default));
        await new GetConsolidatedPickListHandler(db, new Permissions(PermissionKeys.Pullout.Confirm), new SvcUser()).Handle(new GetConsolidatedPickListQuery(), default);
    }
}

public class BrandPickerMappingTests
{
    private sealed class Users : GodrejWMS.Application.Common.Interfaces.IUserManagementService
    {
        public static readonly GodrejWMS.Application.Common.Interfaces.UserAccountDto Picker = new("u-pick", "picker@x.com", "Pat Picker", true, ["Pickers"]);
        public static readonly GodrejWMS.Application.Common.Interfaces.UserAccountDto Other = new("u-pick2", "second@x.com", "Sam Second", true, ["Pickers"]);
        public static readonly GodrejWMS.Application.Common.Interfaces.UserAccountDto Inactive = new("u-off", "off@x.com", "Off Picker", false, ["Pickers"]);
        public static readonly GodrejWMS.Application.Common.Interfaces.UserAccountDto Boss = new("u-boss", "boss@x.com", "Hed Super", true, ["Head Supervisor"]);

        public Task<IReadOnlyList<GodrejWMS.Application.Common.Interfaces.UserAccountDto>> ListUsersAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GodrejWMS.Application.Common.Interfaces.UserAccountDto>>([Picker, Other, Inactive, Boss]);
        public Task<IReadOnlyList<GodrejWMS.Application.Common.Interfaces.UserAccountDto>> ListAllUsersAsync(CancellationToken cancellationToken) => ListUsersAsync(cancellationToken);
        public Task<GodrejWMS.Application.Common.Interfaces.UserAccountDto?> GetUserAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<(string UserId, string TemporaryPassword)> CreateUserAsync(string email, string fullName, string role, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetActiveAsync(string userId, bool isActive, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpdateUserAsync(string userId, string email, string fullName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteUserAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetRoleAsync(string userId, string role, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string> ResetPasswordAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class AllowAll : GodrejWMS.Application.Common.Permissions.IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class Who(string id) : GodrejWMS.Application.Common.Interfaces.ICurrentUserService
    {
        public string? UserId => id;
        public string? UserName => id;
        public bool IsInRole(string role) => true;
        public IReadOnlyList<string> Roles => ["Superadmin"];
    }

    private static async Task<(AppDbContext Db, Brand A, Brand B)> SeedAsync()
    {
        var db = TestDbContextFactory.Create();
        // Head Supervisors can pick too, yet are not offered: only users with the Pickers role are.
        db.RolePermissions.Add(new RolePermission { RoleName = "Pickers", PermissionKey = PermissionKeys.Pullout.Pick, IsGranted = true });
        db.RolePermissions.Add(new RolePermission { RoleName = "Head Supervisor", PermissionKey = PermissionKeys.Pullout.Pick, IsGranted = true });
        var a = new Brand { Code = "AER" };
        var b = new Brand { Code = "GK" };
        db.Brands.AddRange(a, b, new Brand { Code = "OLD", IsActive = false });
        await db.SaveChangesAsync();
        return (db, a, b);
    }

    private static Task<int> Set(AppDbContext db, string userId, params int[] brands) =>
        new SetPickerBrandsHandler(db, new Users(), new SvcClock(), new SvcUser()).Handle(new SetPickerBrandsCommand(userId, brands), default);

    [Fact]
    public async Task OnlyActivePickersAndActiveBrandsAreOffered()
    {
        var (db, a, b) = await SeedAsync();
        using var _ = db;
        await Set(db, "u-pick", a.Id);

        var mapping = await new GetBrandPickerMappingHandler(db, new Users()).Handle(new GetBrandPickerMappingQuery(), default);

        Assert.Equal(["Pat Picker", "Sam Second"], mapping.Pickers.Select(p => p.FullName));   // not the inactive one, not the supervisor
        Assert.Equal(["AER", "GK"], mapping.Brands.Select(x => x.Code));                        // not the deactivated brand
        Assert.Equal([("u-pick", a.Id)], mapping.Assignments.Select(x => (x.UserId, x.BrandId)));
    }

    [Fact]
    public async Task SettingBrands_ReplacesThePickersMapping_AndLeavesOtherPickersAlone()
    {
        var (db, a, b) = await SeedAsync();
        using var _ = db;
        await Set(db, "u-pick", a.Id, b.Id);
        await Set(db, "u-pick2", b.Id);

        Assert.Equal(1, await Set(db, "u-pick", a.Id, a.Id));                                    // a repeated brand counts once
        Assert.Equal(1, await Set(db, "u-pick", a.Id));                                          // saving the same again changes nothing

        var rows = db.BrandPickerAssignments.AsNoTracking().OrderBy(r => r.UserId).ThenBy(r => r.BrandId).ToList();
        Assert.Equal([("u-pick", a.Id), ("u-pick2", b.Id)], rows.Select(r => (r.UserId, r.BrandId)));
        Assert.All(rows, r => Assert.Equal("svc@godrejwms.local", r.AssignedByUserName));
        Assert.Equal(0, await Set(db, "u-pick", []));                                            // none clears it
        Assert.Single(db.BrandPickerAssignments);
    }

    [Fact]
    public async Task RefusesANonPickerAnInactivePickerAndAnUnknownBrand()
    {
        var (db, a, _) = await SeedAsync();
        using var _ = db;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Set(db, "u-boss", a.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Set(db, "u-off", a.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Set(db, "u-pick", 9999));
        Assert.Empty(db.BrandPickerAssignments);
        Assert.False(new SetPickerBrandsValidator().Validate(new SetPickerBrandsCommand("", [])).IsValid);
    }

    [Fact]
    public async Task MyList_ShowsOnlyTheMappedBrands_ShowAllShowsEverything_AndTheDefaultFollowsTheMapping()
    {
        var (db, a, b) = await SeedAsync();
        using var _ = db;
        var warehouse = new Warehouse { Id = 1, Code = "W", Name = "W" };
        db.Warehouses.Add(warehouse);
        var rack = new Rack { WarehouseId = 1, Code = "A", Columns = 2, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        rack.PalletPositions.Add(new PalletPosition { Column = 1, Level = 1, LocationCode = "A-01-01", MaxPallets = 1 });
        db.Racks.Add(rack);
        Material Make(long n, Brand brand, string aop) => new()
        {
            MaterialNumber = n, Description = "M" + n, DesignType = "X", PackSize = 1, GrossWeightKg = 1, LengthMm = 1, WidthMm = 1, HeightMm = 1,
            PalletCapacityBoxes = 50, SeasonId = SeasonIds.Rainy, Brand = brand, AopDescription = new AopDescription { Code = aop }
        };
        var m1 = Make(40000001, a, "AIR");
        var m2 = Make(40000002, b, "GKS");
        db.Materials.AddRange(m1, m2);
        await db.SaveChangesAsync();
        foreach (var (material, boxes, reference) in new[] { (m1, 10m, "P1"), (m2, 20m, "P2") })
        {
            db.PulloutTransactions.Add(new PulloutTransaction
            {
                ReferenceNumber = reference, WarehouseId = 1, IsConfirmed = true, UploadHash = reference,
                Lines = { new PulloutTransactionLine { MaterialId = material.Id, RequestedQuantityBoxes = boxes,
                    Picks = { new PulloutPick { PalletPositionId = rack.PalletPositions.Single().Id, MfgMonth = 202610, QuantityBoxes = boxes } } } }
            });
        }

        await db.SaveChangesAsync();
        await Set(db, "u-pick", a.Id);

        async Task<ConsolidatedPickListDto> List(string user, bool? mine) =>
            await new GetConsolidatedPickListHandler(db, new AllowAll(), new Who(user)).Handle(new GetConsolidatedPickListQuery(mine), default);

        var byDefault = await List("u-pick", null);                                  // mapped: My List is the default
        Assert.True(byDefault.HasMapping && byDefault.MineOnly);
        Assert.Equal(["AIR"], byDefault.Groups.Select(g => g.AopCode));
        Assert.Equal(["AER"], byDefault.MyBrandCodes);

        var all = await List("u-pick", false);
        Assert.False(all.MineOnly);
        Assert.Equal(["AIR", "GKS"], all.Groups.Select(g => g.AopCode));

        var unmapped = await List("u-pick2", null);                                  // nothing mapped: everything, and no My List
        Assert.False(unmapped.HasMapping);
        Assert.False(unmapped.MineOnly);
        Assert.Equal(2, unmapped.Groups.Count);
        Assert.Empty((await List("u-pick2", true)).Groups);                          // asking for My List without brands shows nothing

        var cards = await new GetConsolidatedPickCardsHandler(db, new AllowAll(), new Who("u-pick"))
            .Handle(new GetConsolidatedPickCardsQuery(m2.AopDescriptionId, true), default);
        Assert.Empty(cards.Cards);                                                   // another brand's AOP code is not on My List
        Assert.Single((await new GetConsolidatedPickCardsHandler(db, new AllowAll(), new Who("u-pick"))
            .Handle(new GetConsolidatedPickCardsQuery(m2.AopDescriptionId, false), default)).Cards);
    }

    [Fact]
    public async Task OnlyThePermissionHoldersMayOpenTheMapping()
    {
        var (db, _, _) = await SeedAsync();
        using var _ = db;
        Assert.Contains(PermissionKeys.Pullout.AssignBrandPickers, PermissionKeys.All);
        var attribute = typeof(GetBrandPickerMappingQuery).GetCustomAttributes(typeof(RequiresPermissionAttribute), false).Cast<RequiresPermissionAttribute>().Single();
        Assert.Contains(PermissionKeys.Pullout.AssignBrandPickers, attribute.AnyOf);
    }
}
