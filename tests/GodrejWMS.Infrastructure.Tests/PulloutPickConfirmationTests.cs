using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Application.Features.Pullout.Queries;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

public class PulloutPickConfirmationTests
{
    private sealed record Setup(AppDbContext Db, Material Material, PalletPosition TopLevel, PalletPosition Ground, PalletPosition Other, string Reference);

    /// <summary>A-01-01 (the "level 6" bin) holds 50 boxes; a pullout of 45 has been uploaded, so 45 are deducted and 5 remain.
    /// A-02-01 is an empty ground bin and A-03-01 holds 60 boxes of the same material for correction tests.</summary>
    private static async Task<Setup> SeedAsync(bool legacyDraft = false, string? databaseName = null)
    {
        var db = databaseName is null ? TestDbContextFactory.Create() : TestDbContextFactory.Create(databaseName);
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
        // Allocation is FIFO by rack order, so the 45 come from A-01-01.
        var result = await submit.Handle(new SubmitPulloutCommand(
            [new SubmitPulloutLine(material.MaterialNumber, 45)],
            WarehouseId: 1,
            PreviewOnly: legacyDraft), default);
        return new Setup(db, material, positions[0], positions[1], positions[2], result.ReferenceNumber);
    }

    private static ConfirmPulloutPickHandler Handler(AppDbContext db) =>
        new(db, TestServices.Posting(db), new PickAllow(), new SvcClock(), new SvcUser());

    private static ConfirmPulloutPicklistHandler Picklist(AppDbContext db) =>
        new(db, TestServices.Posting(db), TestServices.Uow(db), new PickAllow(), new SvcClock(), new SvcUser());

    private static Task<ConfirmPulloutPicklistResult> ConfirmPicklistAsync(AppDbContext db) =>
        Picklist(db).Handle(new ConfirmPulloutPicklistCommand(db.PulloutTransactions.AsNoTracking().Single().Id), default);

    private static decimal OnHand(AppDbContext db, PalletPosition position) =>
        db.StockBatches.AsNoTracking().Where(b => b.PalletPositionId == position.Id).Sum(b => (decimal?)b.QuantityBoxes) ?? 0;

    [Fact]
    public async Task PickingTheAllocatedQuantity_ConfirmsThePick_AndLeavesTheRestOnTheShelf()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pick = s.Db.PulloutPicks.Single();

        var result = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pick.Id, 45), default);

        Assert.Equal(45, result.PickedBoxes);
        Assert.Equal(5, result.RemainingAtSourceBoxes);
        var saved = s.Db.PulloutPicks.AsNoTracking().Single();
        Assert.NotNull(saved.PickedAt);
        Assert.Equal(45, saved.PickedQuantityBoxes);
        Assert.Equal(5, OnHand(s.Db, s.TopLevel));
    }

    [Fact]
    public async Task RemainderMove_IgnoresAGrnPutawayThatIsStillGitIn_ButWarnsAboutStockAlreadyOnTheShelf()
    {
        // A-02-01 (50-box pallet) is empty on the shelf, but a GRN has 52 boxes of another material on the vehicle (GIT-IN) reserved
        // for it. The 5 leftover boxes are physically in hand, so the move is accepted: the supervisor re-routes the GIT-IN put-away
        // when the vehicle is unloaded. Boxes already on the shelf still count - A-03-01 holds 60 of its 50, which gives a warning.
        var s = await SeedAsync();
        using var _ = s.Db;
        var other = new Material
        {
            MaterialNumber = 40000002, Description = "O", DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 50, SeasonId = SeasonIds.Rainy
        };
        var grn = new InwardTransaction { WarehouseId = 1, ReferenceNumber = "GRN-GITIN" };
        var line = new InwardTransactionLine { InwardTransaction = grn, Material = other, MfgMonth = 202612, RequestedQuantityBoxes = 52, AllocatedQuantityBoxes = 52 };
        line.Putaways.Add(new InwardPutaway { PalletPositionId = s.Ground.Id, QuantityBoxes = 52, AllocationReason = "seed" });
        grn.Lines.Add(line);
        s.Db.InwardTransactions.Add(grn);
        await s.Db.SaveChangesAsync();
        var pick = s.Db.PulloutPicks.Single();

        var full = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pick.Id, 45, new PulloutRemainderMove(s.Other.Id, 5)), default);
        Assert.Contains("over capacity", full.Warning);
        Assert.Null(s.Db.PulloutPicks.AsNoTracking().Single().PickedAt);

        var result = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pick.Id, 45, new PulloutRemainderMove(s.Ground.Id, 5)), default);
        Assert.Null(result.Warning);
        Assert.Equal("A-02-01", result.DestinationLocationCode);
        Assert.Equal(5, OnHand(s.Db, s.Ground)); // moved when the pick is submitted

        var confirmed = await ConfirmPicklistAsync(s.Db);
        Assert.Equal(0, confirmed.MovedBoxes); // already moved: Loading Completed does not move it again
        Assert.Equal(5, OnHand(s.Db, s.Ground));
    }

    [Fact]
    public async Task AnAppliedMove_IsFinal_AndLoadingCompletedInAnotherSessionDoesNotMoveItAgain()
    {
        // The picker moved the remainder to A-02-01 when submitting the pick. The supervisor's screen (long-lived context) loaded the
        // pick-list before that. A second, different move is refused, and Loading Completed from the supervisor's context neither moves
        // the boxes again nor brings them back.
        var database = Guid.NewGuid().ToString();
        var s = await SeedAsync(databaseName: database);
        using var supervisor = s.Db;
        using var picker = TestDbContextFactory.Create(database);
        var pickId = supervisor.PulloutPicks.AsNoTracking().Single().Id;
        var loadedEarly = await supervisor.PulloutPicks.SingleAsync();
        var fourth = new PalletPosition { RackId = s.Ground.RackId, Column = 4, Level = 1, LocationCode = "A-04-01", MaxPallets = 1 };
        picker.PalletPositions.Add(fourth);
        await picker.SaveChangesAsync();

        await Handler(picker).Handle(new ConfirmPulloutPickCommand(pickId, 45, new PulloutRemainderMove(s.Ground.Id, 5)), default);
        Assert.NotNull(picker.PulloutPicks.AsNoTracking().Single().MoveAppliedAt);

        var second = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Handler(picker).Handle(new ConfirmPulloutPickCommand(pickId, 45, new PulloutRemainderMove(fourth.Id, 5)), default));
        Assert.Contains("final", second.Message);
        // Re-submitting the pick without a move keeps the applied move.
        await Handler(picker).Handle(new ConfirmPulloutPickCommand(pickId, 45), default);

        Assert.Null(loadedEarly.MoveAppliedAt); // what the supervisor's context saw first
        var confirmed = await ConfirmPicklistAsync(supervisor);

        Assert.Equal(0, confirmed.MovedBoxes);
        Assert.Equal(5, OnHand(supervisor, s.Ground));
        Assert.Equal(0, OnHand(supervisor, s.TopLevel));
        Assert.Equal(0, OnHand(supervisor, supervisor.PalletPositions.Single(x => x.LocationCode == "A-04-01")));
        Assert.Equal(2, supervisor.StockLedgerEntries.AsNoTracking().Count(e => e.EntryType == StockLedgerEntryTypes.PickRelocate));
    }

    [Fact]
    public async Task SubmittingTheSamePickTwice_WithAMoveEachTime_SavesBothMoves()
    {
        // PICK-20261224-000003: picked 44 of 45 and moved the box handed back to A-02-01; reopened, picked 43 and moved the next box
        // handed back to A-02-01 again. Both boxes must end up there, not only the first.
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.AsNoTracking().Single().Id;

        var first = await Handler(s.Db).Handle(
            new ConfirmPulloutPickCommand(pickId, 44, new PulloutRemainderMove(s.Ground.Id, 1), MoveIsNew: true), default);
        Assert.Equal(1, first.MovedBoxes);
        Assert.Equal(1, OnHand(s.Db, s.Ground));

        var second = await Handler(s.Db).Handle(
            new ConfirmPulloutPickCommand(pickId, 43, new PulloutRemainderMove(s.Ground.Id, 1), MoveIsNew: true), default);

        Assert.Equal(1, second.MovedBoxes);
        Assert.Equal(1, second.ReturnedToStockBoxes);
        Assert.Equal(2, OnHand(s.Db, s.Ground));
        Assert.Equal(5, OnHand(s.Db, s.TopLevel)); // the 5 never picked stay; both handed-back boxes moved on
        var saved = s.Db.PulloutPicks.AsNoTracking().Single();
        Assert.Equal(43, saved.PickedQuantityBoxes);
        Assert.Equal(s.Ground.Id, saved.MoveToPalletPositionId);
        Assert.Equal(2, saved.MoveQuantityBoxes);
        var relocations = s.Db.StockLedgerEntries.AsNoTracking()
            .Where(e => e.EntryType == StockLedgerEntryTypes.PickRelocate && e.PalletPositionId == s.Ground.Id)
            .Select(e => e.QuantityBoxes).ToList();
        Assert.Equal(new decimal[] { 1, 1 }, relocations);

        // Loading Completed moves nothing again.
        var confirmed = await ConfirmPicklistAsync(s.Db);
        Assert.Equal(0, confirmed.MovedBoxes);
        Assert.Equal(2, OnHand(s.Db, s.Ground));
    }

    [Fact]
    public async Task ASecondMoveToAnotherLocation_AddsToTheFirst_AndShowsTheLatestDestination()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.AsNoTracking().Single().Id;
        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45, new PulloutRemainderMove(s.Ground.Id, 2), MoveIsNew: true), default);

        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45, new PulloutRemainderMove(s.Other.Id, 3), true, "Room on the pallet", MoveIsNew: true), default);

        Assert.Equal(2, OnHand(s.Db, s.Ground));
        Assert.Equal(63, OnHand(s.Db, s.Other));
        Assert.Equal(0, OnHand(s.Db, s.TopLevel));
        var saved = s.Db.PulloutPicks.AsNoTracking().Single();
        Assert.Equal(s.Other.Id, saved.MoveToPalletPositionId);
        Assert.Equal(5, saved.MoveQuantityBoxes);
    }

    [Fact]
    public async Task AnOlderApp_ResendingTheMoveItAlreadyMade_NeverMovesTwice_AndIsToldWhenItHandsBoxesBack()
    {
        // Older app versions re-send the move they show from the last submit, without MoveIsNew.
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.AsNoTracking().Single().Id;
        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 44, new PulloutRemainderMove(s.Ground.Id, 1)), default);

        // Same values again: a plain re-submit, nothing moves twice.
        var again = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 44, new PulloutRemainderMove(s.Ground.Id, 1)), default);
        Assert.Equal(0, again.MovedBoxes);
        Assert.Equal(1, OnHand(s.Db, s.Ground));

        // Handing one more box back with the same move: refused with a clear message instead of quietly leaving the box behind.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 43, new PulloutRemainderMove(s.Ground.Id, 1)), default));
        Assert.Contains("already moved to A-02-01", refused.Message);
        Assert.Contains("Update the app", refused.Message);
        Assert.Equal(1, OnHand(s.Db, s.Ground));
        Assert.Equal(5, OnHand(s.Db, s.TopLevel));
        Assert.Equal(44, s.Db.PulloutPicks.AsNoTracking().Single().PickedQuantityBoxes);
    }

    [Fact]
    public async Task ASecondMove_CannotTakeMoreThanIsLeftAtThePickLocation()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.AsNoTracking().Single().Id;
        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45, new PulloutRemainderMove(s.Ground.Id, 5), MoveIsNew: true), default);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45, new PulloutRemainderMove(s.Ground.Id, 1), MoveIsNew: true), default));

        Assert.Contains("Only 0 box(es) remain", error.Message);
        Assert.Equal(5, OnHand(s.Db, s.Ground));
    }

    [Fact]
    public async Task RemainderMove_IsCarriedOutWhenThePickIsSubmitted()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pick = s.Db.PulloutPicks.Single();

        var result = await Handler(s.Db).Handle(
            new ConfirmPulloutPickCommand(pick.Id, 45, new PulloutRemainderMove(s.Ground.Id, 5)), default);

        // The boxes move right away: the source no longer shows them while the picker carries them to the new location.
        Assert.Equal(5, result.MovedBoxes);
        Assert.Equal("A-02-01", result.DestinationLocationCode);
        Assert.Equal(0, OnHand(s.Db, s.TopLevel));
        Assert.Equal(5, OnHand(s.Db, s.Ground));
        var relocation = s.Db.StockLedgerEntries.AsNoTracking().Where(e => e.EntryType == StockLedgerEntryTypes.PickRelocate).OrderBy(e => e.Id).ToList();
        Assert.Equal(new decimal[] { -5, 5 }, relocation.Select(e => e.QuantityBoxes).ToArray());
        var saved = s.Db.PulloutPicks.AsNoTracking().Single();
        Assert.Equal(s.Ground.Id, saved.MoveToPalletPositionId);
        Assert.Equal(5, saved.MoveQuantityBoxes);
        Assert.NotNull(saved.MoveAppliedAt);

        var confirmed = await ConfirmPicklistAsync(s.Db);

        Assert.Equal(0, confirmed.MovedBoxes);
        Assert.Equal(0, OnHand(s.Db, s.TopLevel));
        Assert.Equal(5, OnHand(s.Db, s.Ground));
        Assert.Equal(2, s.Db.StockLedgerEntries.AsNoTracking().Count(e => e.EntryType == StockLedgerEntryTypes.PickRelocate));
    }

    [Fact]
    public async Task NoMoveChosen_LeavesTheRemainderWhereItIs_EvenAfterThePickListIsConfirmed()
    {
        var s = await SeedAsync();
        using var _ = s.Db;

        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(s.Db.PulloutPicks.Single().Id, 45), default);
        await ConfirmPicklistAsync(s.Db);

        Assert.Equal(5, OnHand(s.Db, s.TopLevel));
        Assert.Equal(0, OnHand(s.Db, s.Ground));
        Assert.Empty(s.Db.StockLedgerEntries.AsNoTracking().Where(e => e.EntryType == StockLedgerEntryTypes.PickRelocate));
    }

    [Fact]
    public async Task PicksCanBeEditedAgain_UntilThePickListIsConfirmed()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.Single().Id;

        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45), default);
        // Changed their mind: fewer boxes found.
        var again = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 40), default);

        Assert.Equal(5, again.ReturnedToStockBoxes);
        var edited = s.Db.PulloutPicks.AsNoTracking().Single();
        Assert.Equal(40, edited.PickedQuantityBoxes);
        Assert.Null(edited.MoveToPalletPositionId);

        await ConfirmPicklistAsync(s.Db);

        // After the pick-list is confirmed the picks are final.
        var locked = await Assert.ThrowsAsync<InvalidOperationException>(() => Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45), default));
        Assert.Contains("already been confirmed", locked.Message);
    }

    [Fact]
    public async Task RemainderCanMoveIntoAVirtualLocation_WhichBecomesInUseWhenThePickIsSubmitted()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var virtuals = TestServices.Virtuals(s.Db);
        var spare = await virtuals.AcquireAsync(1, null);
        await virtuals.ReleaseIfEmptyAsync(spare);
        await s.Db.SaveChangesAsync();
        Assert.Equal(VirtualLocationStatus.Free, spare.VirtualStatus);

        await Handler(s.Db).Handle(
            new ConfirmPulloutPickCommand(s.Db.PulloutPicks.Single().Id, 45, new PulloutRemainderMove(spare.Id, 5)), default);

        Assert.Equal(5, OnHand(s.Db, spare));
        Assert.Equal(VirtualLocationStatus.InUse, s.Db.PalletPositions.AsNoTracking().Single(p => p.Id == spare.Id).VirtualStatus);

        await ConfirmPicklistAsync(s.Db);
        Assert.Equal(5, OnHand(s.Db, spare));
    }

    [Fact]
    public async Task RemainderThatExceedsThePalletSize_Warns_ThenMovesWithAReasonWhenSubmittedAgain()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.Single().Id;
        var move = new PulloutRemainderMove(s.Other.Id, 5);

        // A-03-01 already holds 60 boxes of the material - more than one 50-box pallet: a warning, and nothing is saved.
        var warned = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45, move), default);
        Assert.Contains("over capacity", warned.Warning);
        Assert.Null(s.Db.PulloutPicks.AsNoTracking().Single().PickedAt);
        Assert.Equal(5, OnHand(s.Db, s.TopLevel));
        Assert.Equal(60, OnHand(s.Db, s.Other));

        // Submitting again needs a reason.
        var noReason = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45, move, AcknowledgeWarning: true), default));
        Assert.Contains("reason", noReason.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(s.Db.PulloutPicks.AsNoTracking().Single().PickedAt);

        var done = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45, move, AcknowledgeWarning: true, OverrideReason: "Rack has room physically"), default);
        Assert.Null(done.Warning);
        Assert.Equal(0, OnHand(s.Db, s.TopLevel));
        Assert.Equal(65, OnHand(s.Db, s.Other));
        Assert.Equal("Rack has room physically", s.Db.PulloutPicks.AsNoTracking().Single().MoveOverrideReason);
    }

    [Fact]
    public async Task InvalidDestinationsAndQuantities_AreRejected()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.Single().Id;

        async Task<string> Fail(ConfirmPulloutPickCommand command) =>
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Handler(s.Db).Handle(command, default))).Message;

        Assert.Contains("different location", await Fail(new(pickId, 45, new PulloutRemainderMove(s.TopLevel.Id, 5))));
        Assert.Contains("not found", await Fail(new(pickId, 45, new PulloutRemainderMove(99999, 5))));
        Assert.Contains("Only 5 box(es) remain", await Fail(new(pickId, 45, new PulloutRemainderMove(s.Ground.Id, 6))));
        // (a failed command clears the context, so the position is read again before it is changed)
        (await s.Db.PalletPositions.FirstAsync(p => p.Id == s.Ground.Id)).IsActive = false;
        await s.Db.SaveChangesAsync();
        Assert.Contains("not active", await Fail(new(pickId, 45, new PulloutRemainderMove(s.Ground.Id, 5))));
        Assert.Contains("Only 5 more box(es)", await Fail(new(pickId, 51))); // 45 allocated + the 5 still on the shelf is the limit
        Assert.Null(s.Db.PulloutPicks.AsNoTracking().Single().PickedAt);
    }

    [Fact]
    public async Task PickingMoreThanAllocated_TakesTheExtraFromTheShelf_WhenThePickIsSubmitted()
    {
        var s = await SeedAsync();
        using var _ = s.Db;

        // 45 allocated, 5 more still on the shelf: the picker took all 50 for an order line that asked for more.
        var result = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(s.Db.PulloutPicks.Single().Id, 50), default);

        Assert.Equal(5, result.AdditionalBoxes);
        Assert.Equal(0, result.RemainingAtSourceBoxes);
        // Deducted at once, so planned = picked and nothing is left to settle later.
        Assert.Equal(0, OnHand(s.Db, s.TopLevel));
        var line = s.Db.PulloutTransactionLines.AsNoTracking().Single();
        Assert.Equal(50, line.PickedQuantityBoxes);
        Assert.Equal(50, s.Db.PulloutPicks.AsNoTracking().Single().QuantityBoxes);
        var deduction = s.Db.StockLedgerEntries.AsNoTracking().Where(e => e.EntryType == StockLedgerEntryTypes.PickChange).Single();
        Assert.Equal(-5, deduction.QuantityBoxes);

        await ConfirmPicklistAsync(s.Db);

        Assert.Equal(0, OnHand(s.Db, s.TopLevel));
        Assert.Single(s.Db.StockLedgerEntries.AsNoTracking().Where(e => e.EntryType == StockLedgerEntryTypes.PickChange));
    }

    [Fact]
    public async Task LoweringAnExtraPick_ReturnsTheExtraBoxesToTheShelf()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.Single().Id;

        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 50), default);
        Assert.Equal(0, OnHand(s.Db, s.TopLevel));

        var lowered = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pickId, 45), default);

        Assert.Equal(5, lowered.ReturnedToStockBoxes);
        Assert.Equal(5, OnHand(s.Db, s.TopLevel));
        Assert.Equal(45, s.Db.PulloutTransactionLines.AsNoTracking().Single().PickedQuantityBoxes);
    }

    [Fact]
    public async Task ShortPick_ReturnsTheMissingBoxesToStock_AtOnce_AndLoadingCompletedChangesNothingMore()
    {
        var s = await SeedAsync();
        using var _ = s.Db;

        var result = await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(s.Db.PulloutPicks.Single().Id, 40), default);

        Assert.Equal(5, result.ReturnedToStockBoxes);
        Assert.Equal(10, result.RemainingAtSourceBoxes); // 5 never taken + 5 handed back
        // The shortfall is back in stock and the line reflects what was really picked straight away.
        Assert.Equal(10, OnHand(s.Db, s.TopLevel));
        Assert.Equal(40, s.Db.PulloutTransactionLines.AsNoTracking().Single().PickedQuantityBoxes);

        await ConfirmPicklistAsync(s.Db);

        Assert.Equal(10, OnHand(s.Db, s.TopLevel));
        var line = s.Db.PulloutTransactionLines.AsNoTracking().Single();
        Assert.Equal(40, line.PickedQuantityBoxes);
        Assert.Equal(GodrejWMS.Domain.Enums.AllocationStatus.Partial, line.Status);
        Assert.Equal(40, s.Db.PulloutPicks.AsNoTracking().Single().QuantityBoxes);
    }

    [Fact]
    public async Task RemainderQueryAndSuggestions_PointToGroundLevelAndSameSkuLocations()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pickId = s.Db.PulloutPicks.AsNoTracking().Single().Id;

        var remainder = await new GetPickRemainderHandler(s.Db).Handle(new GetPickRemainderQuery(pickId), default);
        Assert.Equal(5, remainder.RemainingBoxes);
        Assert.Equal(45, remainder.PlannedBoxes);
        Assert.False(remainder.IsPicked);

        // A-03-01 holds 60 boxes (over a 50-box pallet), so it has no room; the empty ground bin is offered first.
        var suggestions = await new GetRelocationSuggestionsHandler(s.Db).Handle(new GetRelocationSuggestionsQuery(pickId, 5), default);
        var best = Assert.Single(suggestions);
        Assert.Equal("A-02-01", best.LocationCode);
        Assert.Equal(1, best.Level);
        Assert.Contains("ground", best.Reason);
    }

    [Fact]
    public async Task PickerPickList_ListsPostedPulloutsWithUnconfirmedPicks_UntilEveryPickIsConfirmed()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var list = new GetPickerPendingPulloutsHandler(s.Db, new PickAllow());

        var pending = Assert.Single((await list.Handle(new GetPickerPendingPulloutsQuery(), default)).Items);
        Assert.Equal(s.Reference, pending.ReferenceNumber);
        Assert.Equal(0, pending.PickedCount);
        Assert.Equal(1, pending.PickCount);

        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(s.Db.PulloutPicks.AsNoTracking().Single().Id, 45), default);

        // Every pick is confirmed, but the pick-list stays on the picker's list until they press Confirm on it.
        Assert.Single((await list.Handle(new GetPickerPendingPulloutsQuery(), default)).Items);

        await new ConfirmPulloutPicklistHandler(s.Db, TestServices.Posting(s.Db), TestServices.Uow(s.Db), new PickAllow(), new SvcClock(), new SvcUser())
            .Handle(new ConfirmPulloutPicklistCommand(s.Db.PulloutTransactions.AsNoTracking().Single().Id), default);
        Assert.Empty((await list.Handle(new GetPickerPendingPulloutsQuery(), default)).Items);
    }

    [Fact]
    public async Task PickerPickList_ListsLegacyDraftWithAllocatedPicks_AndPostsActualQuantityOnFinalConfirm()
    {
        var s = await SeedAsync(legacyDraft: true);
        using var _ = s.Db;
        var list = new GetPickerPendingPulloutsHandler(s.Db, new PickAllow());

        var pending = Assert.Single((await list.Handle(new GetPickerPendingPulloutsQuery(), default)).Items);
        Assert.Equal(s.Reference, pending.ReferenceNumber);
        Assert.False(s.Db.PulloutTransactions.AsNoTracking().Single().IsConfirmed);
        Assert.Equal(50, OnHand(s.Db, s.TopLevel));

        var detail = await new GetPulloutDetailHandler(s.Db).Handle(new GetPulloutDetailQuery(pending.Id), default);
        var persistedPick = Assert.Single(Assert.Single(detail.Lines).Picks);
        Assert.Equal(s.Db.PulloutPicks.AsNoTracking().Single().Id, persistedPick.PickId);
        Assert.Equal(45, persistedPick.QuantityBoxes);

        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(s.Db.PulloutPicks.AsNoTracking().Single().Id, 45), default);
        await ConfirmPicklistAsync(s.Db);

        var saved = s.Db.PulloutTransactions.AsNoTracking().Single();
        Assert.True(saved.IsConfirmed);
        Assert.NotNull(saved.ConfirmedAt);
        Assert.Equal(5, OnHand(s.Db, s.TopLevel));
        Assert.Empty((await list.Handle(new GetPickerPendingPulloutsQuery(), default)).Items);
    }

    [Fact]
    public async Task ConfirmingThePickList_NeedsEveryPickConfirmed_ThenSetsThePickReferenceToConfirmed()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var pulloutId = s.Db.PulloutTransactions.AsNoTracking().Single().Id;
        var confirm = new ConfirmPulloutPicklistHandler(s.Db, TestServices.Posting(s.Db), TestServices.Uow(s.Db), new PickAllow(), new SvcClock(), new SvcUser());
        var history = new GetPulloutHistoryHandler(s.Db);

        // Posted on upload: not confirmed until the picker says so.
        Assert.False((await new GetPulloutDetailHandler(s.Db).Handle(new GetPulloutDetailQuery(pulloutId), default)).PickingConfirmed);
        Assert.False(Assert.Single((await history.Handle(new GetPulloutHistoryQuery(), default)).Items).IsConfirmed);

        var early = await Assert.ThrowsAsync<InvalidOperationException>(() => confirm.Handle(new ConfirmPulloutPicklistCommand(pulloutId), default));
        Assert.Contains("Confirm every pick first", early.Message);

        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(s.Db.PulloutPicks.AsNoTracking().Single().Id, 45), default);
        var result = await confirm.Handle(new ConfirmPulloutPicklistCommand(pulloutId), default);

        Assert.Equal(1, result.PickCount);
        var detail = await new GetPulloutDetailHandler(s.Db).Handle(new GetPulloutDetailQuery(pulloutId), default);
        Assert.True(detail.PickingConfirmed);
        Assert.NotNull(detail.PickingConfirmedByUserName);
        Assert.True(Assert.Single((await history.Handle(new GetPulloutHistoryQuery(), default)).Items).IsConfirmed);

        // It can no longer be confirmed again, and after Loading Completed (the truck has left) it can no longer be rejected.
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirm.Handle(new ConfirmPulloutPicklistCommand(pulloutId), default));
        var stockBefore = s.Db.StockBatches.AsNoTracking().Sum(b => b.QuantityBoxes);
        var reject = new RejectPulloutHandler(s.Db, TestServices.Posting(s.Db), TestServices.Uow(s.Db), new SvcClock(), new SvcUser());
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reject.Handle(new RejectPulloutCommand(detail.ReferenceNumber, "Cancelled after pick"), default));
        Assert.Contains("Loading Completed", blocked.Message);
        Assert.False(s.Db.PulloutTransactions.AsNoTracking().Single().IsRejected);
        Assert.Equal(stockBefore, s.Db.StockBatches.AsNoTracking().Sum(b => b.QuantityBoxes));
    }

    [Fact]
    public async Task OverridingFifo_NeedsAReason_ButKeepingFifoDoesNot()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        // Newer stock (NOV|2026) sits in the ground bin; the allocated pick is the oldest PKM (OCT|2026).
        s.Db.StockBatches.Add(new StockBatch { MaterialId = s.Material.Id, PalletPositionId = s.Ground.Id, MfgMonth = 202611, QuantityBoxes = 50 });
        await s.Db.SaveChangesAsync();
        var change = new ChangePulloutPickLocationHandler(s.Db, TestServices.Posting(s.Db), TestServices.Uow(s.Db));
        ChangePulloutPickLocationCommand ToNewer(string reason) => new(
            s.Reference, s.Material.MaterialNumber, "A-01-01", "OCT|2026", [new PulloutPickSource(s.Ground.Id, "NOV|2026", 45)], reason);

        var options = await new GetPulloutPickChangeOptionsHandler(s.Db).Handle(
            new GetPulloutPickChangeOptionsQuery(s.Reference, s.Material.MaterialNumber, "A-01-01", "OCT|2026"), default);
        Assert.True(options.Single(o => o.LocationCode == "A-02-01").BreaksFifo);
        Assert.False(options.Single(o => o.LocationCode == "A-03-01").BreaksFifo);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => change.Handle(ToNewer(""), default));
        Assert.Contains("overrides FIFO", refused.Message);
        Assert.Equal(45, s.Db.PulloutPicks.AsNoTracking().Single().QuantityBoxes);
        Assert.Equal(5, OnHand(s.Db, s.TopLevel)); // nothing moved

        await change.Handle(ToNewer("Older stock is damaged"), default);
        var pick = s.Db.PulloutPicks.AsNoTracking().Single();
        Assert.Equal(s.Ground.Id, pick.PalletPositionId);
        Assert.Equal("Older stock is damaged", pick.OverrideReason);

        // Keeping FIFO (another location of the oldest PKM) needs no reason at all.
        var freeChange = await change.Handle(new ChangePulloutPickLocationCommand(
            s.Reference, s.Material.MaterialNumber, "A-02-01", "NOV|2026", [new PulloutPickSource(s.Other.Id, "OCT|2026", 45)], ""), default);
        Assert.Equal(s.Other.Id, s.Db.PulloutPicks.AsNoTracking().Single().PalletPositionId);
        Assert.Equal("Location changed", s.Db.PulloutPicks.AsNoTracking().Single().OverrideReason); // marks a hand-chosen location so Refresh Pick leaves it alone
    }

    /// <summary>Regression test for the merged-row bug: GetPulloutDetailQuery used to collapse two
    /// PulloutPick rows sharing one location+PKM into a single display row with the SUMMED
    /// quantity, while "Confirm pick" could only ever act on the first underlying PickId - so
    /// confirming the (wrong) summed quantity against one record left the merged row stuck showing
    /// "To pick" even though a confirm had genuinely succeeded. Each real pick must now come back
    /// as its own row, so what the picker sees always matches exactly what Confirm pick acts on.</summary>
    [Fact]
    public async Task TwoPicksAtTheSameLocationAndPkm_AreNeverMerged_AndConfirmEachIndependently()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var line = s.Db.PulloutTransactionLines.Single();
        var originalPick = s.Db.PulloutPicks.Single();

        // A second, independent pick for the same line that happens to land at the exact same
        // location+PKM as the first (e.g. two separate FIFO batches, or a prior "Change location"
        // that redirected part of the line here) - the scenario the merge bug required.
        s.Db.PulloutPicks.Add(new PulloutPick
        {
            PulloutTransactionLineId = line.Id,
            PalletPositionId = originalPick.PalletPositionId,
            MfgMonth = originalPick.MfgMonth,
            QuantityBoxes = 19
        });
        await s.Db.SaveChangesAsync();

        var detailBefore = await new GetPulloutDetailHandler(s.Db).Handle(new GetPulloutDetailQuery(line.PulloutTransactionId), default);
        var picks = Assert.Single(detailBefore.Lines).Picks;
        Assert.Equal(2, picks.Count); // not merged into one 64-box row
        Assert.Equal([45, 19], picks.Select(p => p.QuantityBoxes).OrderDescending());

        // Confirming the first pick for exactly its own planned quantity must not be reported as
        // done for the second, still-untouched pick.
        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(originalPick.Id, 45), default);

        var detailAfter = await new GetPulloutDetailHandler(s.Db).Handle(new GetPulloutDetailQuery(line.PulloutTransactionId), default);
        var afterPicks = Assert.Single(detailAfter.Lines).Picks;
        Assert.Equal(2, afterPicks.Count);
        Assert.NotNull(afterPicks.Single(p => p.PickId == originalPick.Id).PickedAt);
        Assert.Null(afterPicks.Single(p => p.PickId != originalPick.Id).PickedAt);
    }

    [Fact]
    public async Task ChangingThePickLocation_OfAPostedPullout_HandsBackTheOldSourceAndTakesFromTheNewOne()
    {
        var s = await SeedAsync();
        using var _ = s.Db;
        var change = new ChangePulloutPickLocationHandler(s.Db, TestServices.Posting(s.Db), TestServices.Uow(s.Db));

        await change.Handle(new ChangePulloutPickLocationCommand(
            s.Reference, s.Material.MaterialNumber, "A-01-01", "OCT|2026",
            [new PulloutPickSource(s.Other.Id, "OCT|2026", 45)], "Closer to dispatch"), default);

        Assert.Equal(50, OnHand(s.Db, s.TopLevel)); // the 45 are back
        Assert.Equal(15, OnHand(s.Db, s.Other));
        var pick = s.Db.PulloutPicks.AsNoTracking().Single();
        Assert.Equal(s.Other.Id, pick.PalletPositionId);
        Assert.Equal("Closer to dispatch", pick.OverrideReason);
        Assert.Contains(s.Db.StockLedgerEntries.AsNoTracking(), e => e.EntryType == StockLedgerEntryTypes.PickChange && e.QuantityBoxes == 45);

        // A confirmed pick can still be re-pointed until the pick-list is confirmed (it comes back unconfirmed); after that it is final.
        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(pick.Id, 45), default);
        await change.Handle(new ChangePulloutPickLocationCommand(
            s.Reference, s.Material.MaterialNumber, "A-03-01", "OCT|2026",
            [new PulloutPickSource(s.TopLevel.Id, "OCT|2026", 45)], ""), default);
        Assert.Null(s.Db.PulloutPicks.AsNoTracking().Single().PickedAt);
        await Handler(s.Db).Handle(new ConfirmPulloutPickCommand(s.Db.PulloutPicks.AsNoTracking().Single().Id, 45), default);
        await ConfirmPicklistAsync(s.Db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => change.Handle(new ChangePulloutPickLocationCommand(
            s.Reference, s.Material.MaterialNumber, "A-01-01", "OCT|2026",
            [new PulloutPickSource(s.Other.Id, "OCT|2026", 45)], "Too late"), default));
    }
}

file sealed class PickAllow : IPermissionService
{
    public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);
}
