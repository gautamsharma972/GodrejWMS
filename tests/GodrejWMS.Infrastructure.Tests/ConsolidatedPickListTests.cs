using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward.Commands;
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
        new GetConsolidatedPickListHandler(db, Picker).Handle(new GetConsolidatedPickListQuery(), default);

    private static Task<ConsolidatedPickCardsDto> CardsAsync(AppDbContext db, Material material) =>
        new GetConsolidatedPickCardsHandler(db, Picker)
            .Handle(new GetConsolidatedPickCardsQuery(material.BrandId, material.AopDescriptionId), default);

    [Fact]
    public async Task GroupsByBrandAndAop_AndAddsTheSameCellOfSeveralPulloutsIntoOneCard()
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
        Assert.Equal(["AER", "EPHC"], list.Groups.Select(g => g.BrandCode));
        var group = list.Groups[1];
        Assert.Equal(("HIT CHALK", 22m, 2, 2), (group.AopCode, group.TotalBoxes, group.LocationCount, group.VehicleCount));

        var cards = (await CardsAsync(db, seed.First)).Cards;
        Assert.Equal(["A-01-01", "A-02-01"], cards.Select(c => c.LocationCode));
        Assert.Equal(15, cards[0].Boxes);
        var vehicle = Assert.Single(cards[0].Vehicles);
        Assert.Equal(("Vehicle", 15m), (vehicle.Kind, vehicle.Boxes));
        Assert.Equal(["PICK-1", "PICK-2"], vehicle.References.Select(r => r.ReferenceNumber));
        Assert.Null(cards[0].WarehouseCode);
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
    }

    [Fact]
    public async Task LeavesOutSubmittedRejectedAndConfirmed_ButKeepsOlderSavedDrafts()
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

        Assert.Equal(24, (await ListAsync(db)).TotalBoxes);
    }

    [Fact]
    public async Task SubmittingAPick_IncludingASkip_RemovesIt_AndNothingElseChanges_AndShowsTheVehicleNote()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var submit = new SubmitInwardHandler(
            db, TestServices.Placement(db, new PalletAllocationService(db, new SvcClock())), TestServices.Uow(db), new SvcClock(), new SvcUser());
        await submit.Handle(new SubmitInwardCommand([new SubmitInwardLine(40000001, 30, "OCT|2026")], WarehouseId: 1), default);
        await new SubmitPulloutHandler(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser())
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
        await new ConfirmPulloutPickHandler(db, Picker, new SvcClock(), new SvcUser()).Handle(new ConfirmPulloutPickCommand(pick.Id, 0), default);

        var list = await ListAsync(db);
        Assert.Empty(list.Groups);
        Assert.Equal(0, list.TotalBoxes);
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
            new GetConsolidatedPickListHandler(db, new Permissions(PermissionKeys.Pullout.View)).Handle(new GetConsolidatedPickListQuery(), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new GetConsolidatedPickCardsHandler(db, new Permissions()).Handle(new GetConsolidatedPickCardsQuery(null, null), default));
        await new GetConsolidatedPickListHandler(db, new Permissions(PermissionKeys.Pullout.Confirm)).Handle(new GetConsolidatedPickListQuery(), default);
    }
}
