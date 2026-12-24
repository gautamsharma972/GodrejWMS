using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Models;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.CycleCount.Commands;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.PendingOrders;
using GodrejWMS.Application.Features.Pullout;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Application.Features.Pullout.Dtos;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Domain.Enums;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>Draft (pending) orders: an upload saves the order only; Initiate Unloading / Initiate Loading does what the upload used to do.</summary>
public class DraftStatusTests
{
    private const long Code = 40000001;
    private const long OtherCode = 40000002;

    /// <summary>Warehouse 1, rack A with 4 one-pallet bins, two materials with a 50-box pallet, and 50 boxes of the first one in A-01-01.</summary>
    private static async Task<AppDbContext> SeedAsync(string? database = null)
    {
        var db = database is null ? TestDbContextFactory.Create() : TestDbContextFactory.Create(database);
        db.Warehouses.Add(new Warehouse { Id = 1, Code = "GDR1", Name = "Godrej 1" });
        var rack = new Rack { WarehouseId = 1, Code = "A", Columns = 4, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var c = 1; c <= 4; c++)
        {
            rack.PalletPositions.Add(new PalletPosition { Column = c, Level = 1, LocationCode = $"A-{c:00}-01", MaxPallets = 1 });
        }

        db.Racks.Add(rack);
        db.Materials.Add(NewMaterial(Code));
        db.Materials.Add(NewMaterial(OtherCode));
        await db.SaveChangesAsync();
        db.StockBatches.Add(new StockBatch
        {
            MaterialId = db.Materials.Single(m => m.MaterialNumber == Code).Id,
            PalletPositionId = rack.PalletPositions.Single(p => p.Column == 1).Id, MfgMonth = 202610, QuantityBoxes = 50
        });
        await db.SaveChangesAsync();
        return db;
    }

    private static Material NewMaterial(long number) => new()
    {
        MaterialNumber = number, Description = "M" + number, DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
        LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 50, SeasonId = SeasonIds.Rainy
    };

    private static SubmitInwardHandler UploadInward(AppDbContext db) => new(db, TestServices.Uow(db), new SvcClock(), new SvcUser());

    private static InitiateInwardHandler InitiateInward(AppDbContext db) =>
        new(db, TestServices.Placement(db, new PalletAllocationService(db, new SvcClock())), TestServices.Uow(db), new SvcClock(), new SvcUser());

    private static SubmitPulloutHandler UploadPullout(AppDbContext db) =>
        new(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser());

    private static InitiatePulloutHandler InitiatePullout(AppDbContext db) =>
        new(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser());

    private static RejectInwardHandler RejectInward(AppDbContext db) =>
        new(db, TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser());

    private static RejectPulloutHandler RejectPullout(AppDbContext db) =>
        new(db, TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser());

    private static SubmitInwardCommand Grn(int boxes = 30, bool fromFile = false) =>
        new([new SubmitInwardLine(OtherCode, boxes, "OCT|2026")], WarehouseId: 1, VehicleNumber: "MH12AB1234", CheckDuplicateUpload: fromFile);

    private static decimal Stock(AppDbContext db, long code) =>
        db.StockBatches.AsNoTracking().Where(b => b.Material.MaterialNumber == code).Sum(b => (decimal?)b.QuantityBoxes) ?? 0;

    [Fact]
    public async Task InwardUpload_SavesAPendingOrderOnly_AndInitiateUnloadingPostsIt_Once()
    {
        using var db = await SeedAsync();

        var uploaded = await UploadInward(db).Handle(Grn(), default);

        Assert.True(uploaded.IsPending);
        var grn = db.InwardTransactions.AsNoTracking().Single();
        Assert.Equal(OrderStatus.Draft, grn.Status);
        Assert.Null(grn.UploadHash);
        Assert.Null(grn.PostedAt);
        Assert.Equal(AllocationStatus.Pending, db.InwardTransactionLines.AsNoTracking().Single().Status);
        Assert.Empty(db.InwardPutaways.AsNoTracking());
        Assert.Equal(0, Stock(db, OtherCode));

        var initiated = await InitiateInward(db).Handle(new InitiateInwardCommand(uploaded.Id), default);

        Assert.False(initiated.IsPending);
        Assert.Equal(30, Assert.Single(initiated.Lines).AllocatedQuantityBoxes);
        grn = db.InwardTransactions.AsNoTracking().Single();
        Assert.Equal(OrderStatus.Started, grn.Status);
        Assert.NotNull(grn.InitiatedAt);
        Assert.Equal("svc@godrejwms.local", grn.InitiatedByUserName);
        Assert.NotEmpty(db.InwardPutaways.AsNoTracking());
        Assert.Equal(30, Stock(db, OtherCode)); // posted at Initiate: shows as GIT-IN until the picker submits

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => InitiateInward(db).Handle(new InitiateInwardCommand(uploaded.Id), default));
        Assert.Equal(OrderGuards.AlreadyInitiated, again.Message);
        Assert.Equal(30, Stock(db, OtherCode));
    }

    [Fact]
    public async Task PulloutUpload_SavesAPendingOrderOnly_AndInitiateLoadingDeductsIt_Once()
    {
        using var db = await SeedAsync();

        var uploaded = await UploadPullout(db).Handle(new SubmitPulloutCommand([new SubmitPulloutLine(Code, 20, "PLANT-1")], WarehouseId: 1), default);

        Assert.True(uploaded.IsPending);
        Assert.True(uploaded.Id > 0);
        var order = db.PulloutTransactions.AsNoTracking().Single();
        Assert.Equal(OrderStatus.Draft, order.Status);
        Assert.False(order.IsConfirmed);
        Assert.Null(order.UploadHash);
        Assert.Empty(db.PulloutPicks.AsNoTracking());
        Assert.Equal(50, Stock(db, Code));

        var initiated = await InitiatePullout(db).Handle(new InitiatePulloutCommand(uploaded.Id), default);

        Assert.False(initiated.IsPending);
        order = db.PulloutTransactions.AsNoTracking().Single();
        Assert.Equal(OrderStatus.Started, order.Status);
        Assert.True(order.IsConfirmed);
        Assert.NotNull(order.UploadHash);
        Assert.Equal(20, db.PulloutPicks.AsNoTracking().Sum(p => p.QuantityBoxes));
        Assert.Equal(30, Stock(db, Code)); // deducted at Initiate: shows as GIT-OUT until picked

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => InitiatePullout(db).Handle(new InitiatePulloutCommand(uploaded.Id), default));
        Assert.Equal(OrderGuards.AlreadyInitiated, again.Message);
        Assert.Equal(30, Stock(db, Code));
    }

    [Fact]
    public async Task TwoInitiatesFromTwoScreens_PostTheOrderOnlyOnce()
    {
        // Both screens loaded the pending order before either pressed Initiate.
        var database = Guid.NewGuid().ToString();
        using var first = await SeedAsync(database);
        using var second = TestDbContextFactory.Create(database);
        var uploaded = await UploadPullout(first).Handle(new SubmitPulloutCommand([new SubmitPulloutLine(Code, 20)], WarehouseId: 1), default);
        _ = await second.PulloutTransactions.SingleAsync(); // the second screen's copy, still Draft

        await InitiatePullout(first).Handle(new InitiatePulloutCommand(uploaded.Id), default);
        var late = await Assert.ThrowsAsync<InvalidOperationException>(() => InitiatePullout(second).Handle(new InitiatePulloutCommand(uploaded.Id), default));

        Assert.Equal(OrderGuards.AlreadyInitiated, late.Message);
        Assert.Equal(30, Stock(first, Code));
        Assert.Equal(20, first.PulloutPicks.AsNoTracking().Sum(p => p.QuantityBoxes));
    }

    [Fact]
    public async Task ActionsOnAPendingOrder_AreRefusedUntilItIsInitiated()
    {
        using var db = await SeedAsync();
        var pullout = await UploadPullout(db).Handle(new SubmitPulloutCommand([new SubmitPulloutLine(Code, 20)], WarehouseId: 1), default);

        var picklist = new ConfirmPulloutPicklistHandler(db, TestServices.Posting(db), TestServices.Uow(db), new AllowAll(), new SvcClock(), new SvcUser());
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => picklist.Handle(new ConfirmPulloutPicklistCommand(pullout.Id), default));

        Assert.Contains("still pending", refused.Message);
        Assert.Contains("Initiate Loading", refused.Message);
        Assert.Equal(50, Stock(db, Code));
    }

    [Fact]
    public async Task RejectingAPendingOrder_TouchesNoStock_AndTheSameFileCanBeUploadedAgain()
    {
        using var db = await SeedAsync();
        var uploaded = await UploadInward(db).Handle(Grn(fromFile: true), default);

        // The same file again is a duplicate while the first one is pending.
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() => UploadInward(db).Handle(Grn(fromFile: true), default));
        Assert.Contains(uploaded.ReferenceNumber, duplicate.Message);
        Assert.Equal(1, db.InwardTransactions.Count());

        await RejectInward(db).Handle(new RejectInwardCommand(uploaded.Id, "Wrong truck"), default);

        var rejected = db.InwardTransactions.AsNoTracking().Single();
        Assert.True(rejected.IsRejected);
        Assert.Null(rejected.UploadFingerprint);
        Assert.Equal(0, Stock(db, OtherCode));
        Assert.Empty(db.StockLedgerEntries.AsNoTracking());

        var reUploaded = await UploadInward(db).Handle(Grn(fromFile: true), default);
        Assert.True(reUploaded.IsPending);
        Assert.Equal(2, db.InwardTransactions.Count());
    }

    [Fact]
    public async Task RejectingAPendingPullout_TouchesNoStock()
    {
        using var db = await SeedAsync();
        var uploaded = await UploadPullout(db).Handle(new SubmitPulloutCommand([new SubmitPulloutLine(Code, 20)], WarehouseId: 1), default);

        await RejectPullout(db).Handle(new RejectPulloutCommand(uploaded.ReferenceNumber, "Order cancelled"), default);

        Assert.True(db.PulloutTransactions.AsNoTracking().Single().IsRejected);
        Assert.Equal(50, Stock(db, Code));
        Assert.Empty(db.StockLedgerEntries.AsNoTracking());
        await Assert.ThrowsAsync<InvalidOperationException>(() => InitiatePullout(db).Handle(new InitiatePulloutCommand(uploaded.Id), default));
    }

    [Fact]
    public async Task RejectInward_IsRefusedAfterUnloadingCompleted_ButAllowedBefore()
    {
        using var db = await SeedAsync();
        var first = await UploadInward(db).Handle(Grn(), default);
        await InitiateInward(db).Handle(new InitiateInwardCommand(first.Id), default);
        var grn = await db.InwardTransactions.SingleAsync(t => t.Id == first.Id);
        grn.UnloadingCompletedAt = TestServices.Now;
        await db.SaveChangesAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RejectInward(db).Handle(new RejectInwardCommand(first.Id, "Too late"), default));
        Assert.Contains("Unloading Completed", refused.Message);
        Assert.False(db.InwardTransactions.AsNoTracking().Single(t => t.Id == first.Id).IsRejected);

        // An initiated GRN whose unloading is not complete can still be rejected, and its stock comes off again.
        var second = await UploadInward(db).Handle(Grn(10), default);
        await InitiateInward(db).Handle(new InitiateInwardCommand(second.Id), default);
        Assert.Equal(40, Stock(db, OtherCode));
        await RejectInward(db).Handle(new RejectInwardCommand(second.Id, "Wrong truck"), default);
        Assert.Equal(30, Stock(db, OtherCode));
    }

    [Fact]
    public async Task PendingOrders_DoNotBlockACycleCount_ButCannotBeInitiatedWhileItRuns()
    {
        using var db = await SeedAsync();
        var grn = await UploadInward(db).Handle(Grn(), default);
        var pullout = await UploadPullout(db).Handle(new SubmitPulloutCommand([new SubmitPulloutLine(Code, 20)], WarehouseId: 1), default);

        var batch = await new ScheduleCycleCountHandler(db, new AllWarehouses(), new SvcClock(), new SvcUser(), new Notes())
            .Handle(new ScheduleCycleCountCommand(1, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), ["A"], "count", AcknowledgeWarnings: false), default);
        Assert.False(string.IsNullOrEmpty(batch.BatchNumber));

        var inward = await Assert.ThrowsAsync<InvalidOperationException>(() => InitiateInward(db).Handle(new InitiateInwardCommand(grn.Id), default));
        var outward = await Assert.ThrowsAsync<InvalidOperationException>(() => InitiatePullout(db).Handle(new InitiatePulloutCommand(pullout.Id), default));
        Assert.Contains(batch.BatchNumber, inward.Message);
        Assert.Contains(batch.BatchNumber, outward.Message);
        Assert.Equal(OrderStatus.Draft, db.InwardTransactions.AsNoTracking().Single().Status);
        Assert.Equal(OrderStatus.Draft, db.PulloutTransactions.AsNoTracking().Single().Status);
        Assert.Equal(50, Stock(db, Code));
        // No new upload while the count runs either.
        await Assert.ThrowsAsync<InvalidOperationException>(() => UploadInward(db).Handle(Grn(5), default));
    }

    [Fact]
    public async Task PendingInward_IsMarkedPriority_WhenAPulloutIsShortOfItsMaterial()
    {
        using var db = await SeedAsync();
        // A pull-out asks for 20 of the second material, which has no stock; a pending GRN brings 30 of it.
        await UploadPullout(db).Handle(new SubmitPulloutCommand([new SubmitPulloutLine(OtherCode, 20)], WarehouseId: 1), default);
        await UploadInward(db).Handle(new SubmitInwardCommand([new SubmitInwardLine(Code, 5, "OCT|2026")], WarehouseId: 1), default);
        var needed = await UploadInward(db).Handle(Grn(), default);

        var pending = await new GetPendingInwardHandler(db).Handle(new GetPendingInwardQuery(), default);

        Assert.Equal(2, pending.Count);
        var first = pending[0];
        Assert.Equal(needed.Id, first.Id); // priority trucks first
        Assert.Equal(InwardPriority.Priority, first.Priority);
        Assert.Single(first.NeededByPullouts);
        Assert.True(Assert.Single(first.Lines).IsShortForPullout);
        Assert.Equal(InwardPriority.Normal, pending[1].Priority);

        var pullouts = await new GetPendingPulloutsHandler(db).Handle(new GetPendingPulloutsQuery(), default);
        var line = Assert.Single(Assert.Single(pullouts).Lines);
        Assert.Equal(20, line.ShortBoxes);
        Assert.Contains(needed.ReferenceNumber, line.WaitingForTrucks);
    }

    [Fact]
    public async Task GrnAndPickReference_ShowEachOther_UntilTheBoxesArePutAway()
    {
        using var db = await SeedAsync();
        var pullout = await UploadPullout(db).Handle(
            new SubmitPulloutCommand([new SubmitPulloutLine(OtherCode, 20, "PUNE DC")], HeaderFields: new PulloutLoadingSheetFieldsDto(VehicleNumber: "MH12XY0001"), WarehouseId: 1), default);
        var grn = await UploadInward(db).Handle(Grn() with { LrNumber = "LR-77" }, default);

        // Pending GRN <-> pending pull-out: each side names the other, with vehicle (and LR on the truck side).
        var truck = Assert.Single(Assert.Single(await new GetPulloutLinksHandler(db).Handle(new GetPulloutLinksQuery(pullout.Id), default)).Inwards);
        Assert.Equal((grn.Id, "MH12AB1234", "LR-77", true), (truck.Id, truck.VehicleNumber, truck.LrNumber, truck.IsPending));
        var waiting = Assert.Single(Assert.Single(await new GetInwardLinksHandler(db).Handle(new GetInwardLinksQuery(grn.Id), default)).Pullouts);
        Assert.Equal((pullout.Id, "MH12XY0001", "PUNE DC", 20m), (waiting.Id, waiting.VehicleNumber, waiting.Destination, waiting.ShortBoxes));
        var pendingLine = Assert.Single(Assert.Single(await new GetPendingPulloutsHandler(db).Handle(new GetPendingPulloutsQuery(), default)).Lines);
        Assert.Equal("LR-77", Assert.Single(pendingLine.Trucks).LrNumber);
        Assert.Equal("MH12XY0001", Assert.Single(Assert.Single(await new GetPendingInwardHandler(db).Handle(new GetPendingInwardQuery(), default)).NeededBy).VehicleNumber);

        // Unloading initiated: the 30 boxes are on the books but still GIT-IN, so the link stays and the truck shows as being put away.
        await InitiateInward(db).Handle(new InitiateInwardCommand(grn.Id), default);
        db.ChangeTracker.Clear();
        truck = Assert.Single(Assert.Single(await new GetPulloutLinksHandler(db).Handle(new GetPulloutLinksQuery(pullout.Id), default)).Inwards);
        Assert.False(truck.IsPending);
        Assert.Single(Assert.Single(await new GetInwardLinksHandler(db).Handle(new GetInwardLinksQuery(grn.Id), default)).Pullouts);

        // Put away (the picker's submit): the boxes are on the shelf, so neither side waits any more.
        foreach (var putaway in db.InwardPutaways.Where(p => p.InwardTransactionLine.InwardTransactionId == grn.Id))
        {
            putaway.IsPickerPlaced = true;
        }
        await db.SaveChangesAsync();
        Assert.Empty(await new GetPulloutLinksHandler(db).Handle(new GetPulloutLinksQuery(pullout.Id), default));
        Assert.Empty(await new GetInwardLinksHandler(db).Handle(new GetInwardLinksQuery(grn.Id), default));
    }

    [Fact]
    public async Task PickerCounts_IncludePendingOrders_ForUsersWhoMayViewThem()
    {
        using var db = await SeedAsync();
        await UploadInward(db).Handle(Grn(), default);
        await UploadPullout(db).Handle(new SubmitPulloutCommand([new SubmitPulloutLine(Code, 20)], WarehouseId: 1), default);

        var counts = await new GodrejWMS.Application.Features.Inward.Queries.GetPickerPendingCountsHandler(db, new AllowAll())
            .Handle(new GodrejWMS.Application.Features.Inward.Queries.GetPickerPendingCountsQuery(), default);

        Assert.Equal(1, counts.PendingInward);
        Assert.Equal(1, counts.PendingPullouts);
        Assert.Equal(0, counts.PutawayGrns);
        Assert.Equal(0, counts.PulloutPicklists);
    }

    [Theory]
    [InlineData("2026-12-24T18:29:00Z", "2026-12-23T18:30:00Z")] // 23:59 IST on the 24th
    [InlineData("2026-12-24T18:30:00Z", "2026-12-24T18:30:00Z")] // 00:00 IST on the 25th
    [InlineData("2026-12-24T02:00:00Z", "2026-12-23T18:30:00Z")] // 07:30 IST on the 24th
    public void DuplicateChecks_UseTheIndianDay(string nowUtc, string expectedStartUtc)
    {
        var (start, end) = IstDay.RangeUtc(DateTimeOffset.Parse(nowUtc));

        Assert.Equal(DateTimeOffset.Parse(expectedStartUtc), start);
        Assert.Equal(start.AddDays(1), end);
    }

    [Fact]
    public async Task SameVehicleAndDestination_OnTheSameIndianDay_IsADuplicate()
    {
        using var db = await SeedAsync();
        var material = db.Materials.Single(m => m.MaterialNumber == Code);
        // 20:00 UTC on 7 Nov is 01:30 IST on 8 Nov - the same Indian day as "now" (00:00 UTC on 8 Nov = 05:30 IST).
        db.PulloutTransactions.Add(new PulloutTransaction
        {
            WarehouseId = 1, ReferenceNumber = "PICK-EARLIER", VehicleNumber = "MH12AB1234",
            CreatedAt = new DateTimeOffset(2026, 11, 7, 20, 0, 0, TimeSpan.Zero),
            Lines = { new PulloutTransactionLine { MaterialId = material.Id, RequestedQuantityBoxes = 5, PlantName = "PUNE DC" } }
        });
        // 18:00 UTC on 7 Nov is 23:30 IST on 7 Nov - the day before: not a duplicate.
        db.PulloutTransactions.Add(new PulloutTransaction
        {
            WarehouseId = 1, ReferenceNumber = "PICK-YESTERDAY", VehicleNumber = "MH12AB9999",
            CreatedAt = new DateTimeOffset(2026, 11, 7, 18, 0, 0, TimeSpan.Zero),
            Lines = { new PulloutTransactionLine { MaterialId = material.Id, RequestedQuantityBoxes = 5, PlantName = "PUNE DC" } }
        });
        await db.SaveChangesAsync();
        var clock = new SvcClock();

        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PulloutVehicleDuplicateGuard.EnsureNotDuplicateAsync(db, clock, " mh 12 ab 1234 ", ["pune dc"], default));
        Assert.Contains("PICK-EARLIER", duplicate.Message);

        await PulloutVehicleDuplicateGuard.EnsureNotDuplicateAsync(db, clock, "MH12AB1234", ["MUMBAI DC"], default);
        await PulloutVehicleDuplicateGuard.EnsureNotDuplicateAsync(db, clock, "MH12AB9999", ["PUNE DC"], default);

        (await db.PulloutTransactions.SingleAsync(t => t.ReferenceNumber == "PICK-EARLIER")).IsRejected = true;
        await db.SaveChangesAsync();
        await PulloutVehicleDuplicateGuard.EnsureNotDuplicateAsync(db, clock, "MH12AB1234", ["PUNE DC"], default);
    }

    [Theory]
    [InlineData(typeof(RefreshPulloutPicksCommand), PermissionKeys.Pullout.RefreshPick)]
    [InlineData(typeof(RefreshInwardPutawayCommand), PermissionKeys.Inward.RefreshPutaway)]
    [InlineData(typeof(RefreshPostedInwardPutawayCommand), PermissionKeys.Inward.RefreshPutaway)]
    [InlineData(typeof(InitiateInwardCommand), PermissionKeys.Inward.InitiateUnloading)]
    [InlineData(typeof(InitiatePulloutCommand), PermissionKeys.Pullout.InitiateLoading)]
    [InlineData(typeof(GetPendingInwardQuery), PermissionKeys.Inward.ViewPending)]
    [InlineData(typeof(GetPendingPulloutsQuery), PermissionKeys.Pullout.ViewPending)]
    public void NewActions_HaveTheirOwnPermission(Type request, string permission)
    {
        var attribute = request.GetCustomAttributes(typeof(RequiresPermissionAttribute), false).Cast<RequiresPermissionAttribute>().Single();

        Assert.Contains(permission, attribute.AnyOf);
        Assert.Contains(permission, PermissionKeys.All);
    }

    private sealed class AllowAll : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class AllWarehouses : IWarehouseAccessService
    {
        public Task<IReadOnlyList<WarehouseOption>> GetAccessibleWarehousesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WarehouseOption>>([]);
        public Task<bool> HasAccessAsync(int warehouseId, CancellationToken cancellationToken = default) => Task.FromResult(warehouseId == 1);
    }

    private sealed class Notes : IRealtimeNotificationService
    {
        public IDisposable Subscribe(string? userId, IReadOnlyCollection<string> roles, Func<RealtimeNotification, Task> handler) => new Noop();
        public Task PublishAsync(RealtimeNotification notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }
}
