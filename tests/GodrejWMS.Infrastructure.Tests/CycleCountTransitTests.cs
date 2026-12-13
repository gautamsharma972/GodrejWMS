using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.CycleCount;
using GodrejWMS.Application.Features.CycleCount.Commands;
using GodrejWMS.Application.Features.CycleCount.Queries;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>A cycle count while inward put-aways and pullout picks are still open (stock is posted on upload):
/// expected on the rack = book − GIT-IN + GIT-OUT; at close, new book = counted + GIT-IN − GIT-OUT (as when counted) + postings after counting.
/// The open requests then finish normally, without being rejected and uploaded again.</summary>
public class CycleCountTransitTests
{
    private sealed class Access : IWarehouseAccessService
    {
        public Task<IReadOnlyList<WarehouseOption>> GetAccessibleWarehousesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WarehouseOption>>([new WarehouseOption(1, "GDR1", "Godrej 1")]);
        public Task<bool> HasAccessAsync(int warehouseId, CancellationToken cancellationToken = default) => Task.FromResult(warehouseId == 1);
    }

    private sealed class Notes : IRealtimeNotificationService
    {
        public IDisposable Subscribe(string? userId, IReadOnlyCollection<string> roles, Func<RealtimeNotification, Task> handler) => new Noop();
        public Task PublishAsync(RealtimeNotification notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }

    /// <summary>Picker actions after the counter saved: one hour later.</summary>
    private sealed class LaterClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => TestServices.Now.AddHours(1);
        public DateOnly Today => DateOnly.FromDateTime(UtcNow.UtcDateTime);
    }

    /// <summary>Picker actions before the counter saved.</summary>
    private sealed class EarlierClock : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => TestServices.Now.AddHours(-1);
        public DateOnly Today => DateOnly.FromDateTime(UtcNow.UtcDateTime);
    }

    private sealed record Ctx(AppDbContext Db, Material M1, Material M2, int BatchId, List<PalletPosition> Pos, int PutawayId, int PickA1Id, int PickA3Id);

    private static readonly DateTimeOffset Start = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A-01-01  M1 SEP|2026  book 7, GIT-OUT 5 (PICK-1 not picked yet)          → expected 12
    /// A-02-01  M1 OCT|2026  book 50, all GIT-IN (GRN-1 put-away not submitted) → expected 0
    /// A-03-01  M2 SEP|2026  book 0, GIT-OUT 40 (whole location allocated)       → expected 40
    /// A-04-01  M2 OCT|2026  book 20                                             → expected 20
    /// </summary>
    private static async Task<Ctx> SeedAsync(bool start = true)
    {
        var db = TestDbContextFactory.Create();
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GDR1", Name = "Godrej 1" });
        var rack = new Rack { WarehouseId = 1, Code = "A", Columns = 4, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var c = 1; c <= 4; c++) rack.PalletPositions.Add(new PalletPosition { Column = c, Level = 1, LocationCode = $"A-{c:00}-01", MaxPallets = 1 });
        db.Racks.Add(rack);
        Material Make(long n) => new()
        {
            MaterialNumber = n, Description = "M" + n, DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 100, SeasonId = SeasonIds.Rainy, IsActive = true
        };
        var m1 = Make(40000001);
        var m2 = Make(40000002);
        db.Materials.AddRange(m1, m2);
        await db.SaveChangesAsync();
        var pos = rack.PalletPositions.OrderBy(p => p.Column).ToList();

        db.StockBatches.Add(new StockBatch { MaterialId = m1.Id, PalletPositionId = pos[0].Id, MfgMonth = 202609, QuantityBoxes = 7 });
        db.StockBatches.Add(new StockBatch { MaterialId = m1.Id, PalletPositionId = pos[1].Id, MfgMonth = 202610, QuantityBoxes = 50 });
        db.StockBatches.Add(new StockBatch { MaterialId = m2.Id, PalletPositionId = pos[3].Id, MfgMonth = 202610, QuantityBoxes = 20 });

        var putaway = new InwardPutaway { PalletPositionId = pos[1].Id, QuantityBoxes = 50, IsConfirmed = true };
        var grnLine = new InwardTransactionLine
        {
            MaterialId = m1.Id, MfgMonth = 202610, RequestedQuantityBoxes = 50, AllocatedQuantityBoxes = 50, Status = AllocationStatus.Fulfilled, Putaways = { putaway }
        };
        db.InwardTransactions.Add(new InwardTransaction { WarehouseId = 1, ReferenceNumber = "GRN-20261212-000020", PostedAt = Start.AddDays(-1), Lines = { grnLine } });

        var pickA1 = new PulloutPick { PalletPositionId = pos[0].Id, MfgMonth = 202609, QuantityBoxes = 5 };
        var pickA3 = new PulloutPick { PalletPositionId = pos[2].Id, MfgMonth = 202609, QuantityBoxes = 40 };
        db.PulloutTransactions.Add(new PulloutTransaction
        {
            WarehouseId = 1, ReferenceNumber = "PICK-20261212-000006", IsConfirmed = true, UploadHash = "hash", ConfirmedAt = null,
            Lines =
            {
                new PulloutTransactionLine { MaterialId = m1.Id, RequestedQuantityBoxes = 5, PickedQuantityBoxes = 5, Status = AllocationStatus.Fulfilled, Picks = { pickA1 } },
                new PulloutTransactionLine { MaterialId = m2.Id, RequestedQuantityBoxes = 40, PickedQuantityBoxes = 40, Status = AllocationStatus.Fulfilled, Picks = { pickA3 } }
            }
        });
        await db.SaveChangesAsync();

        // Requests not started (0 of N) only warn: the count is scheduled with the acknowledgement.
        var batch = await new ScheduleCycleCountHandler(db, new Access(), new SvcClock(), new SvcUser(), new Notes())
            .Handle(new ScheduleCycleCountCommand(1, Start, End, ["A"], null, true), default);
        if (start) await StartAsync(db, batch.Id);
        return new Ctx(db, m1, m2, batch.Id, pos, putaway.Id, pickA1.Id, pickA3.Id);
    }

    private static Task<CycleCountBatchDto> StartAsync(AppDbContext db, int batchId) =>
        new StartCycleCountHandler(db, new Access(), TestServices.Uow(db), new SvcClock(), new SvcUser(), new Notes()).Handle(new StartCycleCountCommand(batchId), default);

    private static Task<CycleCountCardsDto> Cards(AppDbContext db, int batchId) =>
        new GetCycleCountCardsHandler(db, new Access()).Handle(new GetCycleCountCardsQuery(batchId, "A"), default);

    private static async Task<CycleCountCardDto> Card(Ctx s, string location) =>
        (await Cards(s.Db, s.BatchId)).Cards.Single(c => c.LocationCode == location);

    private static Task<CycleCountCardDto> Ok(AppDbContext db, int cardId) =>
        new VerifyCycleCountCardHandler(db, new Access(), new SvcClock(), new SvcUser()).Handle(new VerifyCycleCountCardCommand(cardId), default);

    private static Task<CycleCountCardDto> Correct(AppDbContext db, int cardId, decimal qty, long? material = null, string? pkm = null) =>
        new CorrectCycleCountCardHandler(db, new Access(), new SvcClock(), new SvcUser()).Handle(new CorrectCycleCountCardCommand(cardId, material, pkm, qty), default);

    private static Task<CycleCountBatchDto> Close(AppDbContext db, int batchId) =>
        new CloseCycleCountHandler(db, new Access(), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser(), new Notes())
            .Handle(new CloseCycleCountCommand(batchId), default);

    private static StockPostingService PostingAt(AppDbContext db, IDateTimeProvider clock) => new(db, TestServices.Virtuals(db), clock, new SvcUser());

    private static Task PickAsync(AppDbContext db, int pickId, decimal picked, IDateTimeProvider clock) =>
        new ConfirmPulloutPickHandler(db, PostingAt(db, clock), new AllowAllPermissions(), clock, new SvcUser()).Handle(new ConfirmPulloutPickCommand(pickId, picked), default);

    private static Task PutAwayAsync(AppDbContext db, int putawayId, decimal quantity, int positionId, IDateTimeProvider clock) =>
        new PickerPlaceInwardPutawayHandler(db, PostingAt(db, clock), TestServices.Git(db), TestServices.Uow(db), new AllowAllPermissions(), new SvcUser(), clock)
            .Handle(new PickerPlaceInwardPutawayCommand(putawayId, quantity, null, positionId, null, AcknowledgeWarning: true), default);

    private static decimal Stock(AppDbContext db, int materialId, int positionId, int pkm) =>
        db.StockBatches.AsNoTracking().Where(b => b.MaterialId == materialId && b.PalletPositionId == positionId && b.MfgMonth == pkm && b.StockSubtypeId == LocationSubtypeIds.Good)
            .Sum(b => (decimal?)b.QuantityBoxes) ?? 0;

    [Fact]
    public async Task Cards_ShowWhatIsExpectedOnTheRack_WithTheBookAndTheBoxesInTransit()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var cards = (await Cards(s.Db, s.BatchId)).Cards;

        var a1 = cards.Single(c => c.LocationCode == "A-01-01");
        Assert.Equal((12m, 7m, 0m, 5m), (a1.SystemQuantityBoxes, a1.BookQuantityBoxes!.Value, a1.GitInBoxes, a1.GitOutBoxes));
        Assert.Equal(["PICK-20261212-000006"], a1.GitOutReferences!);
        Assert.True(a1.HasTransit);

        var a2 = cards.Single(c => c.LocationCode == "A-02-01");
        Assert.Equal((0m, 50m, 50m, 0m), (a2.SystemQuantityBoxes, a2.BookQuantityBoxes!.Value, a2.GitInBoxes, a2.GitOutBoxes));
        Assert.Equal(["GRN-20261212-000020"], a2.GitInReferences!);

        // Book 0 but the boxes are still on the rack: the location gets a card instead of being reported as found stock.
        var a3 = cards.Single(c => c.LocationCode == "A-03-01");
        Assert.Equal((40m, 0m, 40m), (a3.SystemQuantityBoxes, a3.BookQuantityBoxes!.Value, a3.GitOutBoxes));
        Assert.Equal(s.M2.MaterialNumber, a3.SystemMaterialNumber);

        var a4 = cards.Single(c => c.LocationCode == "A-04-01");
        Assert.Equal(20m, a4.SystemQuantityBoxes);
        Assert.False(a4.HasTransit);
    }

    [Fact]
    public async Task CountingWhatIsExpected_ChangesNoStock_AndTheOpenRequestsFinishAfterwards()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        foreach (var c in (await Cards(s.Db, s.BatchId)).Cards) await Ok(s.Db, c.Id);

        // OK confirms the expected figure and keeps the transit figures with the card.
        var a1 = await s.Db.CycleCountCards.AsNoTracking().SingleAsync(c => c.PalletPositionId == s.Pos[0].Id);
        Assert.Equal((12m, 0m, 5m, 7m), (a1.PhysicalQuantityBoxes!.Value, a1.GitInBoxes, a1.GitOutBoxes, a1.BookQuantityBoxes!.Value));

        await Close(s.Db, s.BatchId);
        Assert.Equal(7, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));
        Assert.Equal(50, Stock(s.Db, s.M1.Id, s.Pos[1].Id, 202610));
        Assert.Equal(0, Stock(s.Db, s.M2.Id, s.Pos[2].Id, 202609));
        Assert.Equal(20, Stock(s.Db, s.M2.Id, s.Pos[3].Id, 202610));
        Assert.False(await s.Db.StockLedgerEntries.AnyAsync(e => e.EntryType == StockLedgerEntryTypes.CycleCount));

        // The pending requests were never rejected: the picker finishes them and the book stays right.
        await PickAsync(s.Db, s.PickA1Id, 5, new LaterClock());
        await PickAsync(s.Db, s.PickA3Id, 40, new LaterClock());
        await PutAwayAsync(s.Db, s.PutawayId, 50, s.Pos[1].Id, new LaterClock());
        Assert.Equal(7, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));   // 12 on the rack − 5 picked
        Assert.Equal(50, Stock(s.Db, s.M1.Id, s.Pos[1].Id, 202610));  // 0 on the rack + 50 put away
        Assert.Equal(0, Stock(s.Db, s.M2.Id, s.Pos[2].Id, 202609));   // 40 on the rack − 40 picked
    }

    [Fact]
    public async Task ADifferenceFromTheExpectedQuantity_IsPostedOnTopOfTheBoxesInTransit()
    {
        var s = await SeedAsync();
        using var _ = s.Db;

        var a1 = await Correct(s.Db, (await Card(s, "A-01-01")).Id, 10);  // 2 of the expected 12 missing
        Assert.Equal(-2m, a1.DifferenceBoxes);
        var a2 = await Correct(s.Db, (await Card(s, "A-02-01")).Id, 3);   // 3 boxes on a rack expected empty
        Assert.Equal(3m, a2.DifferenceBoxes);
        await Correct(s.Db, (await Card(s, "A-03-01")).Id, 38);          // 2 of the 40 waiting to be picked missing

        await Close(s.Db, s.BatchId);
        Assert.Equal(5, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));   // 10 counted − 5 still to pick
        Assert.Equal(53, Stock(s.Db, s.M1.Id, s.Pos[1].Id, 202610));  // 3 counted + 50 still on the vehicle
        Assert.Equal(0, Stock(s.Db, s.M2.Id, s.Pos[2].Id, 202609));   // 38 found of the 40 waiting to be picked: the pick is cut to 38
        Assert.Equal(38, (await s.Db.PulloutPicks.AsNoTracking().SingleAsync(p => p.Id == s.PickA3Id)).QuantityBoxes);
        Assert.Contains(s.Db.CycleCountHistory, h => h.Action == CycleCountActions.PickReduced && h.NewValue == "PICK-20261212-000006 pick reduced by 2");

        // The rest of the flow: 5 picked, 50 put away → 5 and 53 are what is really on the rack.
        await PickAsync(s.Db, s.PickA1Id, 5, new LaterClock());
        await PutAwayAsync(s.Db, s.PutawayId, 50, s.Pos[1].Id, new LaterClock());
        Assert.Equal(5, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));
        Assert.Equal(53, Stock(s.Db, s.M1.Id, s.Pos[1].Id, 202610));
    }

    [Fact]
    public async Task PicksAndPutAwaysSubmittedAfterCounting_AreKeptAtClose()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        foreach (var c in (await Cards(s.Db, s.BatchId)).Cards) await Ok(s.Db, c.Id);   // 12, 0, 40, 20 as expected

        // After counting: only 3 of the 5 boxes are picked at A-01 (2 go back to the book now), and the GRN's 50 boxes are put away at A-04
        // instead of A-02 (the book moves with them).
        await PickAsync(s.Db, s.PickA1Id, 3, new LaterClock());
        await PutAwayAsync(s.Db, s.PutawayId, 50, s.Pos[3].Id, new LaterClock());
        Assert.Equal(9, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));
        Assert.Equal(0, Stock(s.Db, s.M1.Id, s.Pos[1].Id, 202610));

        await Close(s.Db, s.BatchId);

        Assert.Equal(9, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));   // 12 counted − 5 then on the pick list + 2 returned = 12 − 3 picked
        Assert.Equal(0, Stock(s.Db, s.M1.Id, s.Pos[1].Id, 202610));   // 0 counted + 50 on the vehicle − 50 put away elsewhere
        Assert.Equal(50, Stock(s.Db, s.M1.Id, s.Pos[3].Id, 202610));  // the GRN's boxes, put away after counting
        Assert.Equal(20, Stock(s.Db, s.M2.Id, s.Pos[3].Id, 202610));
        Assert.False(await s.Db.StockLedgerEntries.AnyAsync(e => e.EntryType == StockLedgerEntryTypes.CycleCount));
    }

    [Fact]
    public async Task APickOrPutAwaySubmittedBeforeCounting_ChangesTheExpectedQuantityOfACardStillToCount()
    {
        var s = await SeedAsync();
        using var _ = s.Db;

        // While the count runs, before A-01 and A-02 are counted, the picker picks all 5 and puts the 50 boxes away where planned.
        await PickAsync(s.Db, s.PickA1Id, 5, new EarlierClock());
        await PutAwayAsync(s.Db, s.PutawayId, 50, s.Pos[1].Id, new EarlierClock());

        var a1 = await Card(s, "A-01-01");
        Assert.Equal((7m, 0m), (a1.SystemQuantityBoxes, a1.GitOutBoxes));
        Assert.False(a1.HasTransit);
        var a2 = await Card(s, "A-02-01");
        Assert.Equal((50m, 0m), (a2.SystemQuantityBoxes, a2.GitInBoxes));

        await Ok(s.Db, a1.Id);
        await Correct(s.Db, a2.Id, 48);
        await Close(s.Db, s.BatchId);
        Assert.Equal(7, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));
        Assert.Equal(48, Stock(s.Db, s.M1.Id, s.Pos[1].Id, 202610));
    }

    [Fact]
    public async Task ACountedCard_KeepsTheFiguresItWasCountedAgainst()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var counted = await Ok(s.Db, (await Card(s, "A-01-01")).Id);
        await PickAsync(s.Db, s.PickA1Id, 5, new LaterClock());

        var again = (await Cards(s.Db, s.BatchId)).Cards.Single(c => c.Id == counted.Id);
        Assert.Equal((12m, 7m, 5m), (again.SystemQuantityBoxes, again.BookQuantityBoxes!.Value, again.GitOutBoxes));
    }

    [Fact]
    public async Task ChangingTheMaterialOnACard_MovesTheStock_AndLeavesTheTransitOfTheListedMaterialInPlace()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        // Expected 12 of M1 at A-01 (7 + 5 to pick); the counter finds 20 of M2 OCT|2026 instead.
        await Correct(s.Db, (await Card(s, "A-01-01")).Id, 20, s.M2.MaterialNumber, "OCT|2026");
        await Close(s.Db, s.BatchId);

        Assert.Equal(0, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));   // no M1 found: the 5 waiting to be picked are not there either
        Assert.Equal(20, Stock(s.Db, s.M2.Id, s.Pos[0].Id, 202610));
        Assert.False(await s.Db.PulloutPicks.AnyAsync(p => p.Id == s.PickA1Id));                       // the whole pick is gone
        var line = await s.Db.PulloutTransactionLines.AsNoTracking().SingleAsync(l => l.MaterialId == s.M1.Id);
        Assert.Equal((0m, AllocationStatus.Failed), (line.PickedQuantityBoxes, line.Status));
    }

    [Fact]
    public async Task FewerBoxesFoundThanWaitingToBePicked_ReducesTheOpenPick_SoNoPhantomStockComesBack()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        // Expected 12 at A-01 (7 in stock + 5 to pick); only 2 are there.
        var card = await Correct(s.Db, (await Card(s, "A-01-01")).Id, 2);
        Assert.Equal(3m, card.PickShortfallBoxes);                    // shown to the counter before the close

        await Close(s.Db, s.BatchId);

        Assert.Equal(0, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));
        var pick = await s.Db.PulloutPicks.AsNoTracking().SingleAsync(p => p.Id == s.PickA1Id);
        Assert.Equal(2m, pick.QuantityBoxes);
        var line = await s.Db.PulloutTransactionLines.AsNoTracking().SingleAsync(l => l.MaterialId == s.M1.Id);
        Assert.Equal((2m, AllocationStatus.Partial), (line.PickedQuantityBoxes, line.Status));
        Assert.Contains("not found at A-01-01 by cycle count", line.Remarks);
        Assert.Contains(s.Db.CycleCountHistory, h => h.Action == CycleCountActions.PickReduced && h.NewValue == "PICK-20261212-000006 pick reduced by 3");
        Assert.DoesNotContain(s.Db.CycleCountHistory, h => h.Action == CycleCountActions.SnapshotDrift);

        // The picker picks the 2 that are there: nothing goes back to the book, and the rack and the book agree (0).
        await PickAsync(s.Db, s.PickA1Id, 2, new LaterClock());
        Assert.Equal(0, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));
    }

    [Fact]
    public async Task APickSubmittedShortAfterCounting_IsNotReducedAgainAtClose()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        await Correct(s.Db, (await Card(s, "A-01-01")).Id, 2);       // 2 of 12 found
        await PickAsync(s.Db, s.PickA1Id, 2, new LaterClock());       // then the picker picks the 2 → 3 back to the book now

        await Close(s.Db, s.BatchId);

        Assert.Equal(0, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));   // 2 counted − 5 to pick + 3 returned after counting
        Assert.Equal(2m, (await s.Db.PulloutPicks.AsNoTracking().SingleAsync(p => p.Id == s.PickA1Id)).QuantityBoxes);
        Assert.DoesNotContain(s.Db.CycleCountHistory, h => h.Action == CycleCountActions.PickReduced);
    }

    [Fact]
    public async Task BoxesAPulloutTakesStraightFromTheInwardVehicle_AreNotExpectedOnTheRack_AndTheirPickIsNeverReduced()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        // GRN-21 posted 10 boxes for A-04; PICK-7 took all 10 before they were racked (PICK-RESERVED): book still 20, all 20 on the rack.
        var reservedRow = new InwardPutaway
        {
            PalletPositionId = s.Pos[3].Id, QuantityBoxes = 10, IsConfirmed = true, IsPickerPlaced = true, IsExcludedLocked = true,
            ExcludedLocation = GodrejWMS.Application.Features.Inward.PutawayPickReservation.Label,
            OverrideReason = GodrejWMS.Application.Features.Inward.PutawayPickReservation.ReasonFor("PICK-7")
        };
        s.Db.InwardTransactions.Add(new InwardTransaction
        {
            WarehouseId = 1, ReferenceNumber = "GRN-21", PostedAt = Start,
            Lines = { new InwardTransactionLine { MaterialId = s.M2.Id, MfgMonth = 202610, RequestedQuantityBoxes = 10, AllocatedQuantityBoxes = 10, Putaways = { reservedRow } } }
        });
        var pick = new PulloutPick { PalletPositionId = s.Pos[3].Id, MfgMonth = 202610, QuantityBoxes = 10 };
        s.Db.PulloutTransactions.Add(new PulloutTransaction
        {
            WarehouseId = 1, ReferenceNumber = "PICK-7", IsConfirmed = true, UploadHash = "h7",
            Lines = { new PulloutTransactionLine { MaterialId = s.M2.Id, RequestedQuantityBoxes = 10, PickedQuantityBoxes = 10, Status = AllocationStatus.Fulfilled, Picks = { pick } } }
        });
        await s.Db.SaveChangesAsync();

        var a4 = await Card(s, "A-04-01");
        Assert.Equal((20m, 0m), (a4.SystemQuantityBoxes, a4.GitOutBoxes));
        await Correct(s.Db, a4.Id, 15);                                // 5 missing from the rack
        await Close(s.Db, s.BatchId);

        Assert.Equal(15, Stock(s.Db, s.M2.Id, s.Pos[3].Id, 202610));
        Assert.Equal(10m, (await s.Db.PulloutPicks.AsNoTracking().SingleAsync(p => p.Id == pick.Id)).QuantityBoxes);
    }

    [Fact]
    public async Task CardsMadeBeforeTheTransitSplit_AreCountedAgainstTheLiveExpectedQuantity()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        // Simulate a count started on the previous version: the card holds the book only.
        var legacy = await s.Db.CycleCountCards.SingleAsync(c => c.PalletPositionId == s.Pos[0].Id);
        legacy.SystemQuantityBoxes = 7;
        legacy.BookQuantityBoxes = null;
        legacy.GitOutBoxes = 0;
        await s.Db.SaveChangesAsync();

        Assert.Equal(12m, (await Card(s, "A-01-01")).SystemQuantityBoxes);
        await Correct(s.Db, legacy.Id, 12);
        Assert.Equal(CycleCountCardState.Verified, (await s.Db.CycleCountCards.AsNoTracking().SingleAsync(c => c.Id == legacy.Id)).State);
        await Close(s.Db, s.BatchId);
        Assert.Equal(7, Stock(s.Db, s.M1.Id, s.Pos[0].Id, 202609));
    }
}
