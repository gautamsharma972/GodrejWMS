using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Inward.Queries;
using GodrejWMS.Application.Features.StockMaster;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>A location with an unsubmitted pick (GIT-OUT) is not suggested for put-away until the picker submits that pick.</summary>
public class PickPendingPutawayTests
{
    private static async Task<(AppDbContext Db, Material Material, PalletPosition First, PulloutTransaction Pullout)> SeedAsync()
    {
        var db = TestDbContextFactory.Create();
        // The change-options list joins these lookup tables.
        db.LocationSubtypes.Add(new LocationSubtype { Id = LocationSubtypeIds.Good, Code = "GOOD", DisplayName = "Good" });
        db.ZoneTypes.Add(new ZoneType { Id = ZoneTypeIds.Reserve, Code = "Reserve", DisplayName = "Reserve" });
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GDR1", Name = "Godrej 1" });
        var rack = new Rack { WarehouseId = 1, Code = "A", Columns = 2, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var c = 1; c <= 2; c++) rack.PalletPositions.Add(new PalletPosition { Column = c, Level = 1, LocationCode = $"A-{c:00}-01", MaxPallets = 1 });
        db.Racks.Add(rack);
        var material = new Material
        {
            MaterialNumber = 40000001, Description = "M", DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 40, SeasonId = SeasonIds.Rainy
        };
        db.Materials.Add(material);
        await db.SaveChangesAsync();

        // A-01-01 holds the same SKU + PKM (normally topped up first) and has a pick nobody has submitted.
        var first = rack.PalletPositions.Single(p => p.Column == 1);
        db.StockBatches.Add(new StockBatch { MaterialId = material.Id, PalletPositionId = first.Id, MfgMonth = 202611, QuantityBoxes = 5 });
        var pullout = new PulloutTransaction
        {
            WarehouseId = 1, ReferenceNumber = "PO-1", IsConfirmed = true, UploadHash = "h",
            Lines = { new PulloutTransactionLine { MaterialId = material.Id, Picks = { new PulloutPick { PalletPositionId = first.Id, MfgMonth = 202611, QuantityBoxes = 28 } } } }
        };
        db.PulloutTransactions.Add(pullout);
        await db.SaveChangesAsync();
        return (db, material, first, pullout);
    }

    private static async Task<string> SuggestedAsync(AppDbContext db, Material material) =>
        (await new PalletAllocationService(db, new SvcClock()).AllocateAsync(material.Id, 10, 202611, 1)).Lines.First().LocationCode;

    [Theory]
    [InlineData("picked")]
    [InlineData("loading completed")]
    [InlineData("rejected")]
    public async Task Location_IsSkippedWhileThePickIsOpen_AndEligibleAgainAfterwards(string how)
    {
        var (db, material, _, pullout) = await SeedAsync();
        using var _db = db;
        Assert.Equal("A-02-01", await SuggestedAsync(db, material));

        if (how == "picked") pullout.Lines.Single().Picks.Single().PickedAt = DateTimeOffset.UtcNow;
        if (how == "loading completed") pullout.ConfirmedAt = DateTimeOffset.UtcNow;
        if (how == "rejected") pullout.IsRejected = true;
        await db.SaveChangesAsync();

        Assert.Equal("A-01-01", await SuggestedAsync(db, material));
    }

    [Fact]
    public async Task WhenNothingElseFits_TheRemarkSaysWhy()
    {
        var (db, material, _, _) = await SeedAsync();
        using var _db = db;

        var result = await new PalletAllocationService(db, new SvcClock()).AllocateAsync(material.Id, 100, 202611, 1);

        Assert.DoesNotContain(result.Lines, l => l.LocationCode == "A-01-01");
        Assert.Contains("GIT-OUT", result.Remarks);
    }

    [Fact]
    public async Task ManualChoices_StillOfferTheLocation_ButFlagIt_AndRackChangeSkipsIt()
    {
        var (db, material, first, _) = await SeedAsync();
        using var _db = db;
        var second = db.PalletPositions.Single(p => p.LocationCode == "A-02-01");
        var putaway = new InwardPutaway { PalletPositionId = second.Id, QuantityBoxes = 10, IsConfirmed = false };
        db.InwardTransactions.Add(new InwardTransaction
        {
            WarehouseId = 1, ReferenceNumber = "GRN-1",
            Lines = { new InwardTransactionLine { MaterialId = material.Id, MfgMonth = 202611, RequestedQuantityBoxes = 10, Putaways = { putaway } } }
        });
        await db.SaveChangesAsync();

        var options = await new GetInwardPalletChangeOptionsHandler(db).Handle(new GetInwardPalletChangeOptionsQuery(putaway.Id), default);
        Assert.True(options.Single(o => o.Id == first.Id).HasOpenPick);
        Assert.False(options.Single(o => o.Id == second.Id).HasOpenPick);

        // Left alone the rack change would prefer A-01-01 (it already holds this SKU).
        await new ChangeInwardPutawayRackHandler(db).Handle(new ChangeInwardPutawayRackCommand([putaway.Id], "A", "test"), default);
        Assert.Equal(second.Id, putaway.PalletPositionId);

        var pending = await StockFlowStatus.PickPendingPositionsAsync(db, 1, default);
        Assert.Equal(["PO-1"], pending[first.Id]);
    }
}
