using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>Two people pressing Initiate on the same pending order at the same moment, against a REAL MySQL (row locks and the
/// header's row version): exactly one posts the order, the other is told it has already been initiated, and stock is posted once.</summary>
public class MySqlDraftInitiateTests
{
    private static string Server => Environment.GetEnvironmentVariable(MySqlFactAttribute.Variable)!.TrimEnd(';') + ";";

    private static AppDbContext Open(string database) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql($"{Server}Database={database};", new MySqlServerVersion(new Version(8, 0, 36)))
                .Options,
            new SvcUser(), new SvcClock());

    private static async Task<(int GrnId, int PulloutId)> SeedAsync(AppDbContext db)
    {
        db.Seasons.Add(new Season { Id = SeasonIds.Rainy, Code = "RAINY", DisplayName = "Rainy" });
        db.SkuMovementTypes.AddRange(
            new SkuMovementType { Id = SkuMovementTypeIds.FastMoving, Code = "FAST", DisplayName = "Fast" },
            new SkuMovementType { Id = SkuMovementTypeIds.SlowMoving, Code = "SLOW", DisplayName = "Slow" });
        db.LocationTypes.AddRange(
            new LocationType { Id = LocationTypeIds.Rack, Code = "RACK", DisplayName = "Rack", AutoPutaway = true },
            new LocationType { Id = LocationTypeIds.Floor, Code = "FLOOR", DisplayName = "Floor" },
            new LocationType { Id = LocationTypeIds.Virtual, Code = "VIRTUAL", DisplayName = "Virtual", AutoPutaway = true });
        db.LocationSubtypes.AddRange(
            new LocationSubtype { Id = LocationSubtypeIds.Good, Code = "GOOD", DisplayName = "Good" },
            new LocationSubtype { Id = LocationSubtypeIds.Damage, Code = "DAMAGE", DisplayName = "Damage" });
        db.ZoneTypes.AddRange(
            new ZoneType { Id = ZoneTypeIds.Reserve, Code = "Reserve", DisplayName = "Reserve" },
            new ZoneType { Id = ZoneTypeIds.Overflow, Code = "Overflow", DisplayName = "Overflow" },
            new ZoneType { Id = ZoneTypeIds.Git, Code = "GIT", DisplayName = "GIT" });
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GDR1", Name = "Godrej 1" });
        var rack = new Rack { WarehouseId = 1, Code = "A", Columns = 4, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var c = 1; c <= 4; c++)
        {
            rack.PalletPositions.Add(new PalletPosition { Column = c, Level = 1, LocationCode = $"A-{c:00}-01", MaxPallets = 1 });
        }

        db.Racks.Add(rack);
        Material NewMaterial(long number) => new()
        {
            MaterialNumber = number, Description = "M" + number, DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 50, SeasonId = SeasonIds.Rainy
        };
        var onShelf = NewMaterial(40000001);
        db.Materials.AddRange(onShelf, NewMaterial(40000002));
        await db.SaveChangesAsync();
        db.StockBatches.Add(new StockBatch { MaterialId = onShelf.Id, PalletPositionId = rack.PalletPositions.Single(p => p.Column == 1).Id, MfgMonth = 202610, QuantityBoxes = 50 });
        await db.SaveChangesAsync();

        var grn = await new SubmitInwardHandler(db, TestServices.Uow(db), new SvcClock(), new SvcUser())
            .Handle(new SubmitInwardCommand([new SubmitInwardLine(40000002, 30, "OCT|2026")], WarehouseId: 1), default);
        var pullout = await new SubmitPulloutHandler(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser())
            .Handle(new SubmitPulloutCommand([new SubmitPulloutLine(40000001, 20)], WarehouseId: 1), default);
        return (grn.Id, pullout.Id);
    }

    private static async Task<string> TryAsync(Func<Task> action)
    {
        try
        {
            await action();
            return "ok";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    [MySqlFact]
    public async Task TwoInitiatesAtTheSameMoment_PostEachOrderOnce_OnMySql()
    {
        var database = $"godrejwms_it_{Guid.NewGuid():N}"[..30];
        await using var setup = Open(database);
        try
        {
            await setup.Database.EnsureCreatedAsync();
            var (grnId, pulloutId) = await SeedAsync(setup);

            await using var a = Open(database);
            await using var b = Open(database);
            InitiateInwardHandler Inward(AppDbContext db) =>
                new(db, TestServices.Placement(db, new PalletAllocationService(db, new SvcClock())), TestServices.Uow(db), new SvcClock(), new SvcUser());
            InitiatePulloutHandler Pullout(AppDbContext db) =>
                new(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser());

            var inward = await Task.WhenAll(
                TryAsync(() => Inward(a).Handle(new InitiateInwardCommand(grnId), default)),
                TryAsync(() => Inward(b).Handle(new InitiateInwardCommand(grnId), default)));
            var outward = await Task.WhenAll(
                TryAsync(() => Pullout(a).Handle(new InitiatePulloutCommand(pulloutId), default)),
                TryAsync(() => Pullout(b).Handle(new InitiatePulloutCommand(pulloutId), default)));

            Assert.Equal(["ok", OrderGuards.AlreadyInitiated], inward.OrderBy(x => x == "ok" ? 0 : 1).ToArray());
            Assert.Equal(["ok", OrderGuards.AlreadyInitiated], outward.OrderBy(x => x == "ok" ? 0 : 1).ToArray());

            await using var check = Open(database);
            Assert.Equal(OrderStatus.Started, (await check.InwardTransactions.SingleAsync()).Status);
            Assert.Equal(OrderStatus.Started, (await check.PulloutTransactions.SingleAsync()).Status);
            // Posted once: 30 boxes in from the GRN, 20 out of the 50 on the shelf.
            Assert.Equal(30m, await check.InwardPutaways.SumAsync(p => p.QuantityBoxes));
            Assert.Equal(30m, await check.StockBatches.Where(b => b.Material.MaterialNumber == 40000002).SumAsync(b => b.QuantityBoxes));
            Assert.Equal(20m, await check.PulloutPicks.SumAsync(p => p.QuantityBoxes));
            Assert.Equal(30m, await check.StockBatches.Where(b => b.Material.MaterialNumber == 40000001).SumAsync(b => b.QuantityBoxes));
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync();
        }
    }
}
