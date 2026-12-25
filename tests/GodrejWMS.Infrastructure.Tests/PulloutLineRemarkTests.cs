using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Pullout;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>The pull-out line remark always shows the line's current picked and requested quantities, over every pick of the line
/// (PICK-20261224-000003: 10 requested, 7 picked, but the remark still said "Picker picked 2 of 5").</summary>
public class PulloutLineRemarkTests
{
    private sealed record Setup(AppDbContext Db, Material Material, PalletPosition TopLevel, PalletPosition Ground, PalletPosition Other, int PulloutId);

    /// <summary>A-01-01 holds 50 boxes and A-03-01 60 boxes of one material (same PKM); a pullout of 45 is posted, all from A-01-01.</summary>
    private static async Task<Setup> SeedAsync(decimal requested = 45)
    {
        var db = TestDbContextFactory.Create();
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GDR1", Name = "Godrej 1" });
        var rack = new Rack { WarehouseId = 1, Code = "A", Columns = 3, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var c = 1; c <= 3; c++)
        {
            rack.PalletPositions.Add(new PalletPosition { Column = c, Level = 1, LocationCode = $"A-{c:00}-01", MaxPallets = 1 });
        }

        db.Racks.Add(rack);
        var material = new Material
        {
            MaterialNumber = 40000001, Description = "M", DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 50, SeasonId = SeasonIds.Rainy
        };
        db.Materials.Add(material);
        await db.SaveChangesAsync();
        var positions = rack.PalletPositions.OrderBy(p => p.Column).ToList();
        db.StockBatches.Add(new StockBatch { MaterialId = material.Id, PalletPositionId = positions[0].Id, MfgMonth = 202610, QuantityBoxes = 50 });
        db.StockBatches.Add(new StockBatch { MaterialId = material.Id, PalletPositionId = positions[2].Id, MfgMonth = 202610, QuantityBoxes = 60 });
        await db.SaveChangesAsync();

        var submit = new PostingSubmitPulloutHandler(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser());
        await submit.Handle(new SubmitPulloutCommand([new SubmitPulloutLine(material.MaterialNumber, requested)], WarehouseId: 1), default);
        return new Setup(db, material, positions[0], positions[1], positions[2], db.PulloutTransactions.AsNoTracking().Single().Id);
    }

    private static ConfirmPulloutPickHandler Pick(AppDbContext db) =>
        new(db, TestServices.Posting(db), new RemarkAllow(), new SvcClock(), new SvcUser());

    private static AddPulloutPickHandler Add(AppDbContext db) =>
        new(db, TestServices.Posting(db), TestServices.Uow(db), new SvcClock());

    private static Task<ConfirmPulloutPicklistResult> LoadingCompletedAsync(Setup s) =>
        new ConfirmPulloutPicklistHandler(s.Db, TestServices.Posting(s.Db), TestServices.Uow(s.Db), new RemarkAllow(), new SvcClock(), new SvcUser())
            .Handle(new ConfirmPulloutPicklistCommand(s.PulloutId), default);

    private static PulloutTransactionLine Line(AppDbContext db) => db.PulloutTransactionLines.AsNoTracking().Single();

    private static int FirstPickId(AppDbContext db) => db.PulloutPicks.AsNoTracking().OrderBy(p => p.Id).First().Id;

    [Theory]
    [InlineData(7, 10, true, "Picker picked 7 of 10 box(es).")]
    [InlineData(2.5, 5, true, "Picker picked 2.5 of 5 box(es).")]
    [InlineData(0, 10, false, "Insufficient good stock - 10 box(es) short across all pickable locations.")]
    [InlineData(3, 10, false, "Insufficient good stock - 7 box(es) short across all pickable locations.")]
    [InlineData(10, 10, true, null)]
    [InlineData(12, 10, true, null)]
    public void TheRemark_IsBuiltFromTheCurrentQuantities(decimal picked, decimal requested, bool pickSubmitted, string? expected) =>
        Assert.Equal(expected, PulloutLineRemarks.For(picked, requested, pickSubmitted));

    [Fact]
    public async Task ResubmittingAPick_LowerThenHigher_RewritesTheRemarkEachTime()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = FirstPickId(s.Db);

        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 44), default);
        Assert.Equal("Picker picked 44 of 45 box(es).", Line(s.Db).Remarks);

        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 40), default);
        Assert.Equal("Picker picked 40 of 45 box(es).", Line(s.Db).Remarks);

        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 43), default);
        Assert.Equal("Picker picked 43 of 45 box(es).", Line(s.Db).Remarks);

        // Back to the full quantity, and then extra boxes: a fully picked line has no remark.
        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45), default);
        Assert.Null(Line(s.Db).Remarks);
        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 47), default);
        Assert.Null(Line(s.Db).Remarks);
        Assert.Equal(47, Line(s.Db).PickedQuantityBoxes);
    }

    [Fact]
    public async Task SupervisorAddToPickList_AfterAShortPick_CountsEveryPickOfTheLine()
    {
        // The reported case: a short pick at the first location, then the supervisor adds the same material from another location.
        var s = await SeedAsync(requested: 10);
        using var _ = s.Db;
        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(FirstPickId(s.Db), 2), default);
        Assert.Equal("Picker picked 2 of 10 box(es).", Line(s.Db).Remarks);

        await Add(s.Db).Handle(new AddPulloutPickCommand(s.PulloutId, s.Material.Id, s.Other.Id, 5), default);

        var line = Line(s.Db);
        Assert.Equal((15m, 7m), (line.RequestedQuantityBoxes, line.PickedQuantityBoxes));
        Assert.Equal("Picker picked 7 of 15 box(es).", line.Remarks);

        // Submitting the added pick unchanged still leaves the remark on the line's totals (both picks), not on the first pick.
        var added = s.Db.PulloutPicks.AsNoTracking().Single(p => p.PalletPositionId == s.Other.Id).Id;
        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(added, 5), default);
        Assert.Equal("Picker picked 7 of 15 box(es).", Line(s.Db).Remarks);
    }

    [Fact]
    public async Task LoadingCompleted_RewritesAnOutOfDateRemark_EvenWhenNoQuantityChanged()
    {
        var s = await SeedAsync(requested: 10);
        using var _ = s.Db;
        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(FirstPickId(s.Db), 7), default);
        // A remark left behind by an older version (the PICK-20261224-000003 state).
        var tracked = s.Db.PulloutTransactionLines.Single();
        tracked.Remarks = "Picker picked 2 of 5 box(es).";
        await s.Db.SaveChangesAsync();
        s.Db.ChangeTracker.Clear();

        await LoadingCompletedAsync(s);

        var line = Line(s.Db);
        Assert.Equal((10m, 7m), (line.RequestedQuantityBoxes, line.PickedQuantityBoxes));
        Assert.Equal("Picker picked 7 of 10 box(es).", line.Remarks);
    }

    [Fact]
    public async Task ALineWithNoStockAtAll_KeepsTheStockShortRemark_AtLoadingCompleted()
    {
        // A second material with no stock gets no pick, so nothing of it is ever submitted: its remark stays the stock-short text.
        var s = await SeedAsync(requested: 10);
        using var _ = s.Db;
        var empty = new Material
        {
            MaterialNumber = 40000009, Description = "E", DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 50, SeasonId = SeasonIds.Rainy
        };
        s.Db.Materials.Add(empty);
        await s.Db.SaveChangesAsync();
        var submit = new PostingSubmitPulloutHandler(s.Db, new PulloutAllocationService(s.Db), TestServices.Posting(s.Db), TestServices.Uow(s.Db), new SvcClock(), new SvcUser());
        var second = await submit.Handle(new SubmitPulloutCommand(
            [new SubmitPulloutLine(s.Material.MaterialNumber, 5), new SubmitPulloutLine(empty.MaterialNumber, 10)], WarehouseId: 1), default);
        var pullout = s.Db.PulloutTransactions.AsNoTracking().Single(t => t.ReferenceNumber == second.ReferenceNumber);
        var emptyLine = () => s.Db.PulloutTransactionLines.AsNoTracking().Single(l => l.PulloutTransactionId == pullout.Id && l.MaterialId == empty.Id);
        Assert.Equal("Insufficient good stock - 10 box(es) short across all pickable locations.", emptyLine().Remarks);
        var pickId = s.Db.PulloutPicks.AsNoTracking().Single(p => p.PulloutTransactionLine.PulloutTransactionId == pullout.Id).Id;
        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 5), default);

        await new ConfirmPulloutPicklistHandler(s.Db, TestServices.Posting(s.Db), TestServices.Uow(s.Db), new RemarkAllow(), new SvcClock(), new SvcUser())
            .Handle(new ConfirmPulloutPicklistCommand(pullout.Id), default);

        Assert.Equal("Insufficient good stock - 10 box(es) short across all pickable locations.", emptyLine().Remarks);
        Assert.Null(s.Db.PulloutTransactionLines.AsNoTracking().Single(l => l.PulloutTransactionId == pullout.Id && l.MaterialId == s.Material.Id).Remarks);
    }

    [Fact]
    public async Task TheRemark_NeverChangesStockOrQuantities()
    {
        var s = await SeedAsync(requested: 10);
        using var _ = s.Db;
        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(FirstPickId(s.Db), 7), default);
        var ledgerBefore = s.Db.StockLedgerEntries.AsNoTracking().Count();
        var stockBefore = s.Db.StockBatches.AsNoTracking().Sum(b => b.QuantityBoxes);

        // Same quantity again: only the remark is (re)written.
        await Pick(s.Db).Handle(new ConfirmPulloutPickCommand(FirstPickId(s.Db), 7), default);

        Assert.Equal(ledgerBefore, s.Db.StockLedgerEntries.AsNoTracking().Count());
        Assert.Equal(stockBefore, s.Db.StockBatches.AsNoTracking().Sum(b => b.QuantityBoxes));
        Assert.Equal((10m, 7m), (Line(s.Db).RequestedQuantityBoxes, Line(s.Db).PickedQuantityBoxes));
    }
}

file sealed class RemarkAllow : IPermissionService
{
    public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);
}
