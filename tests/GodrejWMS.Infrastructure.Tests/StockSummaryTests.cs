using GodrejWMS.Application.Features.StockMaster.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

public class StockSummaryTests
{
    [Fact]
    public async Task DashboardSummary_FollowsTheWorkflowWhereInwardAndPulloutArePostedOnUpload()
    {
        await using var db = TestDbContextFactory.Create();
        var today = new DateTimeOffset(DateTime.Today);
        var yesterday = today.AddHours(-5);

        // Posted GRNs: every put-away is confirmed (posted) at upload; the picker then submits it and a supervisor's Confirm locks it.
        db.InwardTransactions.AddRange(
            PostedGrn("GRN-WORKING", today.AddHours(1), AllocationStatus.Partial,
                Row(10, 1, placedAt: today.AddHours(2)), Row(10, 1), Row(10, 2)),            // 1 put away today, 2 still on the vehicle
            PostedGrn("GRN-TO-CONFIRM", today.AddHours(1), AllocationStatus.Fulfilled,
                Row(5, 3, placedAt: today.AddHours(3))),                                     // all submitted: waits for the supervisor
            PostedGrn("GRN-CONFIRMED", yesterday, AllocationStatus.Partial,
                Row(7, 4, placedAt: yesterday, locked: true)),                               // done: neither pending nor an open exception
            PostedGrn("GRN-REJECTED", today.AddHours(1), AllocationStatus.Failed, Row(9, 5)).Also(t => t.IsRejected = true));
        db.PulloutTransactions.AddRange(
            PostedPullout("PICK-WORKING", today.AddHours(1), AllocationStatus.Partial, 12, confirmedAt: null,
                new PulloutPick { PalletPositionId = 1, MfgMonth = 202610, QuantityBoxes = 8, PickedQuantityBoxes = 6, PickedAt = today.AddHours(2) },
                new PulloutPick { PalletPositionId = 2, MfgMonth = 202610, QuantityBoxes = 4 }),
            PostedPullout("PICK-LOADED", yesterday, AllocationStatus.Fulfilled, 20, confirmedAt: today.AddHours(4),
                new PulloutPick { PalletPositionId = 3, MfgMonth = 202610, QuantityBoxes = 20, PickedQuantityBoxes = 20, PickedAt = yesterday }),
            PostedPullout("PICK-REJECTED", today.AddHours(1), AllocationStatus.Failed, 9, confirmedAt: null).Also(t => t.IsRejected = true));
        await db.SaveChangesAsync();

        var result = await new GetStockSummaryHandler(db).Handle(new GetStockSummaryQuery(), CancellationToken.None);

        // Put-away queue: what the picker still has to put away.
        Assert.Equal((1, 20m, 2), (result.PutawayQueueTransactions, result.PendingPutawayBoxes, result.ReservedLocationCount));
        // Pending confirmations: GRNs not confirmed by the supervisor yet, pullouts not loading-completed.
        Assert.Equal((2, 1), (result.PendingPutawayTransactions, result.PendingPulloutTransactions));
        // Today's inward: uploads, and what the pickers put away today.
        Assert.Equal((2, 35m, 15m), (result.TodayInwardTransactions, result.TodayInwardBoxes, result.TodayConfirmedBoxes));
        // Today's outward: uploads with their ordered boxes, what was picked today, and what was loading-completed today.
        Assert.Equal((1, 12m, 6m), (result.TodayPulloutTransactions, result.TodayPulloutBoxes, result.TodayPickedBoxes));
        Assert.Equal((1, 20m), (result.TodayLoadingCompletedTransactions, result.TodayLoadingCompletedBoxes));
        // Exceptions of open work only: GRN-WORKING and PICK-WORKING; the confirmed GRN and the rejected ones are left out.
        Assert.Equal(2, result.ExceptionLineCount);
    }

    private static InwardPutaway Row(decimal boxes, int positionId, DateTimeOffset? placedAt = null, bool locked = false) => new()
    {
        PalletPositionId = positionId, QuantityBoxes = boxes, IsConfirmed = true, IsPickerPlaced = placedAt is not null,
        ConfirmedAt = placedAt ?? new DateTimeOffset(DateTime.Today).AddDays(-3), IsExcludedLocked = locked
    };

    private static InwardTransaction PostedGrn(string reference, DateTimeOffset createdAt, AllocationStatus status, params InwardPutaway[] rows)
    {
        var line = new InwardTransactionLine
        {
            MaterialId = 1, MfgMonth = 202610, RequestedQuantityBoxes = rows.Sum(r => r.QuantityBoxes),
            AllocatedQuantityBoxes = rows.Sum(r => r.QuantityBoxes), Status = status
        };
        foreach (var row in rows) line.Putaways.Add(row);
        return new InwardTransaction { ReferenceNumber = reference, CreatedAt = createdAt, PostedAt = createdAt, Lines = { line } };
    }

    private static PulloutTransaction PostedPullout(
        string reference, DateTimeOffset createdAt, AllocationStatus status, decimal boxes, DateTimeOffset? confirmedAt, params PulloutPick[] picks)
    {
        var line = new PulloutTransactionLine { MaterialId = 1, RequestedQuantityBoxes = boxes, PickedQuantityBoxes = boxes, Status = status };
        foreach (var pick in picks) line.Picks.Add(pick);
        return new PulloutTransaction
        {
            ReferenceNumber = reference, CreatedAt = createdAt, IsConfirmed = true, UploadHash = reference, ConfirmedAt = confirmedAt, Lines = { line }
        };
    }

    [Fact]
    public async Task Capacity_CountsEmptyLocationsAtDefaultPalletSize_AndUsedLocationsAtTheirMaterial()
    {
        await using var db = TestDbContextFactory.Create();
        var rack = new Rack { Code = "A", Columns = 1, Levels = 3, ShelfLengthMm = 2000, ShelfWidthMm = 2500, ShelfHeightMm = 3600 };
        var used = new PalletPosition { Column = 1, Level = 1, LocationCode = "A-01-01", MaxPallets = 1 };
        var empty1 = new PalletPosition { Column = 1, Level = 2, LocationCode = "A-01-02", MaxPallets = 1 };
        var empty2 = new PalletPosition { Column = 1, Level = 3, LocationCode = "A-01-03", MaxPallets = 2 };
        rack.PalletPositions.Add(used);
        rack.PalletPositions.Add(empty1);
        rack.PalletPositions.Add(empty2);
        db.Racks.Add(rack);
        var material = new Material
        {
            MaterialNumber = 1, Description = "M", DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 60, SeasonId = SeasonIds.Rainy
        };
        db.Materials.Add(material);
        await db.SaveChangesAsync();
        db.StockBatches.Add(new StockBatch { MaterialId = material.Id, PalletPositionId = used.Id, MfgMonth = 202610, QuantityBoxes = 50 });
        await db.SaveChangesAsync();

        var result = await new GetStockSummaryHandler(db).Handle(new GetStockSummaryQuery(), CancellationToken.None);

        // used: 1 pallet x 60 boxes; empty: (1 + 2 pallets) x default 40
        Assert.Equal(2, result.EmptyLocationCount);
        Assert.Equal(120, result.EmptyCapacityBoxes);
        Assert.Equal(180, result.TotalCapacityBoxes);
        Assert.Equal(130m, result.FreeCapacityBoxes); // 180 - 50 stock - 0 pending
    }

    [Fact]
    public async Task DashboardAging_BucketsBoxesByPkmAge_WithTheCodesTheFiltersUse()
    {
        await using var db = TestDbContextFactory.Create();
        var rack = new Rack { Code = "A", Columns = 1, Levels = 5, ShelfLengthMm = 2000, ShelfWidthMm = 2500, ShelfHeightMm = 3600 };
        var positions = Enumerable.Range(1, 5).Select(i => new PalletPosition { Column = 1, Level = i, LocationCode = $"A-01-0{i}", MaxPallets = 1 }).ToList();
        foreach (var position in positions) rack.PalletPositions.Add(position);
        db.Racks.Add(rack);
        Material NewMaterial(long number, Brand? brand, AopDescription? aop) => new()
        {
            MaterialNumber = number, Description = $"M{number}", DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 60, SeasonId = SeasonIds.Rainy, Brand = brand, AopDescription = aop
        };
        var coded = NewMaterial(1, new Brand { Code = "HIT" }, new AopDescription { Code = "HIT CHALK" });
        var plain = NewMaterial(2, null, null);
        db.Materials.AddRange(coded, plain);
        await db.SaveChangesAsync();
        StockBatch Batch(Material material, int position, int pkm, decimal boxes) =>
            new() { MaterialId = material.Id, PalletPositionId = positions[position].Id, MfgMonth = pkm, QuantityBoxes = boxes };
        // Today is 25 Aug 2026: Aug is 24 days old, Jul 55, Jun 85, May 116; a later PKM counts as the youngest.
        db.StockBatches.AddRange(
            Batch(coded, 0, 202608, 10), Batch(coded, 1, 202610, 5), Batch(coded, 2, 202607, 7), Batch(coded, 3, 202606, 4),
            Batch(plain, 4, 202605, 3));
        await db.SaveChangesAsync();

        var rows = await new GetDashboardStockAgingHandler(db, new FixedClock()).Handle(new GetDashboardStockAgingQuery(), CancellationToken.None);

        Assert.Equal(
            [(1L, "HIT", "HIT CHALK", "0-30 days", 15m), (1L, "HIT", "HIT CHALK", "31-60 days", 7m), (1L, "HIT", "HIT CHALK", "61-90 days", 4m),
                (2L, "No Brand", "No AOP", "90+ days", 3m)],
            rows.Select(r => (r.MaterialNumber, r.BrandCode, r.AopCode, r.AgeBucket, r.Boxes)));
    }

    private sealed class FixedClock : GodrejWMS.Application.Common.Interfaces.IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 8, 25, 0, 0, 0, TimeSpan.Zero);
        public DateOnly Today => new(2026, 8, 25);
    }

}

internal static class StockSummaryTestExtensions
{
    public static T Also<T>(this T value, Action<T> change) { change(value); return value; }
}
