using System.Reflection;
using GodrejWMS.Application.Common;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Productivity;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Domain.Entities;
using GodrejWMS.Infrastructure.Persistence;
using GodrejWMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

public class WorkingCalendarTests
{
    // 09:00-18:00 IST, Sunday off. IST = UTC + 5:30.
    private static readonly WorkingCalendar Day = new(9 * 60, 18 * 60, 1, "Asia/Kolkata");

    private static DateTimeOffset Ist(int day, int hour, int minute = 0) =>
        new DateTimeOffset(2026, 11, day, hour, minute, 0, TimeSpan.FromHours(5.5)).ToUniversalTime();

    [Theory]
    [InlineData(27, 10, 27, 12, 120)]   // inside one shift
    [InlineData(27, 17, 28, 10, 120)]   // overnight: one hour on Friday, one on Saturday
    [InlineData(28, 17, 30, 10, 120)]   // across the Sunday off (29 Nov 2026)
    [InlineData(27, 20, 27, 23, 0)]     // entirely after the shift
    [InlineData(27, 6, 27, 20, 540)]    // covers the whole shift
    public void CountsOnlyShiftTime(int fromDay, int fromHour, int toDay, int toHour, int expected) =>
        Assert.Equal(expected, Day.WorkingMinutes(Ist(fromDay, fromHour), Ist(toDay, toHour)));

    [Fact]
    public void AShiftPastMidnight_BelongsToTheDayItStarts()
    {
        var night = new WorkingCalendar(22 * 60, 6 * 60, 1, "Asia/Kolkata");
        // Saturday 23:00 to Sunday 07:00: the Saturday shift counts until 06:00 although Sunday is off.
        Assert.Equal(7 * 60, night.WorkingMinutes(Ist(28, 23), Ist(29, 7)));
        // Sunday night: no shift starts.
        Assert.Equal(0, night.WorkingMinutes(Ist(29, 23), Ist(30, 5)));
    }

    [Fact]
    public void ThePeriodIsTheLast30LocalDays_UnlessDatesAreChosen()
    {
        // 20:00 UTC on 28 Nov is already 29 Nov in India.
        var now = new DateTimeOffset(2026, 11, 28, 20, 0, 0, TimeSpan.Zero);
        var (from, to, start, end) = Day.Period(now, null, null);
        Assert.Equal((new DateOnly(2026, 10, 31), new DateOnly(2026, 11, 29)), (from, to));
        Assert.Equal(new DateTimeOffset(2026, 10, 30, 18, 30, 0, TimeSpan.Zero), start);
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 18, 30, 0, TimeSpan.Zero), end);

        var chosen = Day.Period(now, new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 1));
        Assert.Equal(TimeSpan.FromDays(1), chosen.EndUtc - chosen.StartUtc);
        Assert.Throws<InvalidOperationException>(() => Day.Period(now, new DateOnly(2026, 2, 2), new DateOnly(2026, 2, 1)));
    }

    [Fact]
    public void PieKeepsTheLargestAndAddsUpTheRest()
    {
        var slices = ProductivityPie.Top(Enumerable.Range(1, 12).Select(i => ($"D{i}", (decimal)i)).Append(("Empty", 0m)));
        Assert.Equal(9, slices.Count);
        Assert.Equal(ProductivityPie.Others, ProductivityPie.Top(Enumerable.Range(1, 9).Select(i => ($"D{i}", (decimal)i)))[^1].Name); // never a ninth colour
        Assert.Equal(("D12", 12m), slices[0]);
        Assert.Equal((ProductivityPie.Others, 10m), slices[^1]); // 1 + 2 + 3 + 4
    }
}

public class ProductivityAnalysisTests
{
    private sealed class Accounts(string p2Role = "Pickers") : IUserManagementService
    {
        private readonly UserAccountDto[] All =
        [
            new("u-up", "upload@x.com", "Uma Uploader", true, ["Supervisor"]),
            new("u-p1", "p1@x.com", "Pia One", true, ["Pickers"]),
            new("u-p2", "p2@x.com", "Pat Two", true, [p2Role]),
            new("u-s", "sup@x.com", "Sam Super", true, ["Supervisor"])
        ];

        public Task<IReadOnlyList<UserAccountDto>> ListUsersAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UserAccountDto>>(All);
        public Task<IReadOnlyList<UserAccountDto>> ListAllUsersAsync(CancellationToken cancellationToken) => ListUsersAsync(cancellationToken);
        public Task<UserAccountDto?> GetUserAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<(string UserId, string TemporaryPassword)> CreateUserAsync(string email, string fullName, string role, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetActiveAsync(string userId, bool isActive, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpdateUserAsync(string userId, string email, string fullName, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteUserAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetRoleAsync(string userId, string role, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string> ResetPasswordAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Allow : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class Clock(DateTimeOffset now) : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => now;
        public DateOnly Today => DateOnly.FromDateTime(now.UtcDateTime);
    }

    // Friday 27 Nov 2026, 10:00 IST.
    private static readonly DateTimeOffset Start = new(2026, 11, 27, 4, 30, 0, TimeSpan.Zero);
    private static readonly IDateTimeProvider Now = new Clock(Start.AddHours(30));

    private static Task<ProductivityAnalysisDto> Analyse(AppDbContext db, ProductivityDirection direction, string? user = null, int? warehouse = null) =>
        new GetProductivityAnalysisHandler(db, new Accounts(), Now)
            .Handle(new GetProductivityAnalysisQuery(direction, new DateOnly(2026, 8, 1), new DateOnly(2026, 11, 30), warehouse, user), default);

    private static Task<ProductivityOrdersDto> Orders(AppDbContext db, ProductivityDirection direction, ProductivityOrderFilter filter = ProductivityOrderFilter.All) =>
        new GetProductivityOrdersHandler(db, new Accounts(), Now)
            .Handle(new GetProductivityOrdersQuery(direction, new DateOnly(2026, 8, 1), new DateOnly(2026, 11, 30), Filter: filter), default);

    private static async Task<(List<Material> Materials, List<PalletPosition> Positions)> SeedAsync(AppDbContext db)
    {
        db.Warehouses.AddRange(new Warehouse { Id = 1, Code = "GDR1", Name = "One" }, new Warehouse { Id = 2, Code = "GDR2", Name = "Two" });
        var rack = new Rack { WarehouseId = 1, Code = "A", Columns = 4, Levels = 1, ShelfLengthMm = 1, ShelfWidthMm = 1, ShelfHeightMm = 1 };
        for (var c = 1; c <= 4; c++)
            rack.PalletPositions.Add(new PalletPosition { Column = c, Level = 1, LocationCode = $"A-{c:00}-01", MaxPallets = 1 });
        db.Racks.Add(rack);
        Material New(long number, string aop) => new()
        {
            MaterialNumber = number, Description = $"Material {number}", DesignType = "X", PackSize = 24, GrossWeightKg = 0.5m,
            LengthMm = 100, WidthMm = 100, HeightMm = 100, PalletCapacityBoxes = 50, SeasonId = SeasonIds.Rainy,
            AopDescription = new AopDescription { Code = aop }
        };
        var materials = new List<Material> { New(40000001, "HIT CHALK"), New(40000002, "AIR CARE") };
        db.Materials.AddRange(materials);
        await db.SaveChangesAsync();
        return (materials, rack.PalletPositions.OrderBy(p => p.Column).ToList());
    }

    private static PulloutTransaction Pullout(
        string reference, DateTimeOffset uploaded, int materialId, int positionId, params (string? User, int AfterMinutes, decimal Planned, decimal Picked)[] picks)
    {
        var line = new PulloutTransactionLine
        {
            MaterialId = materialId, PlantName = "Pune", RequestedQuantityBoxes = picks.Sum(p => p.Planned),
            PickedQuantityBoxes = picks.Sum(p => p.Planned)
        };
        foreach (var p in picks)
        {
            line.Picks.Add(new PulloutPick
            {
                PalletPositionId = positionId, MfgMonth = 202610, QuantityBoxes = p.Planned, PickedByUserName = p.User,
                PickedAt = p.User is null ? null : uploaded.AddMinutes(p.AfterMinutes), PickedQuantityBoxes = p.User is null ? null : p.Picked
            });
        }

        return new PulloutTransaction
        {
            ReferenceNumber = reference, WarehouseId = 1, CreatedAt = uploaded, CreatedByUserId = "u-up", UploadHash = reference, IsConfirmed = true,
            Lines = { line }
        };
    }

    [Fact]
    public async Task Outward_RunsFromUploadToLoadingCompleted_AndCreditsEachUserTheirOwnWork()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var (m, p) = (seed.Materials[0].Id, seed.Positions[0].Id);
        // Closed by a picker after 3 hours: p1 submits at +60 and +80, p2 skips at +120.
        var byPicker = Pullout("PICK-1", Start, m, p, ("p1@x.com", 60, 10, 10), ("p1@x.com", 80, 10, 4), ("p2@x.com", 120, 5, 0));
        byPicker.ConfirmedAt = Start.AddMinutes(180);
        byPicker.ConfirmedByUserName = "p1@x.com";
        // Closed by a supervisor after 10 hours: over the 4 hour target.
        var bySupervisor = Pullout("PICK-2", Start, m, p, ("p2@x.com", 540, 20, 20));
        bySupervisor.ConfirmedAt = Start.AddMinutes(600);
        bySupervisor.ConfirmedByUserName = "sup@x.com";
        // Every pick submitted but the button not pressed: still open.
        var waiting = Pullout("PICK-3", Start, m, p, ("p1@x.com", 10, 3, 3));
        var rejected = Pullout("PICK-4", Start, m, p, (null, 0, 7, 0));
        rejected.IsRejected = true;
        rejected.RejectedByUserName = "sup@x.com";
        db.PulloutTransactions.AddRange(byPicker, bySupervisor, waiting, rejected);
        await db.SaveChangesAsync();

        var result = await Analyse(db, ProductivityDirection.Outward);

        var k = result.Kpis;
        Assert.Equal((4, 2, 1, 1, 2), (k.Uploaded, k.Completed, k.Open, k.Rejected, k.Timed));
        Assert.Equal((1, 50), (k.WithinTarget, k.WithinTargetPercent));
        Assert.Equal(390, k.Average!.ElapsedMinutes);                 // (180 + 600) / 2
        Assert.Equal(330, k.Average.WorkingMinutes);                  // 10:00 + 10 h runs 2 h past the 18:00 shift end: (180 + 480) / 2
        var waitingStage = result.Stages[0];
        Assert.Equal(300, waitingStage.Average!.ElapsedMinutes);      // (60 + 540) / 2
        Assert.Equal(30, result.Stages[1].Average!.ElapsedMinutes);   // (60 + 0) / 2
        Assert.Equal(60, result.Stages[2].Average!.ElapsedMinutes);   // (60 + 60) / 2

        var p1 = result.Pickers.Single(x => x.UserName == "p1@x.com");
        Assert.Equal(("Pia One", 2, 3, 17m, 1), (p1.FullName, p1.Orders, p1.Items, p1.Boxes, p1.ShortPicks));
        Assert.Equal(35, p1.AverageResponse!.ElapsedMinutes);         // (60 + 10) / 2
        Assert.Equal(20, p1.TypicalGapMinutes);
        var p2 = result.Pickers.Single(x => x.UserName == "p2@x.com");
        Assert.Equal((2, 20m, 1), (p2.Orders, p2.Boxes, p2.SkippedPicks));

        var closer = result.Completers.Single(x => x.UserName == "p1@x.com");
        Assert.Equal(("Pickers", 1, 180d, 100), (closer.Role, closer.Orders, closer.AverageTat!.ElapsedMinutes, closer.WithinTargetPercent!.Value));
        var supervisor = result.Completers.Single(x => x.UserName == "sup@x.com");
        Assert.Equal((1, 1, 0), (supervisor.Orders, supervisor.Rejections, supervisor.WithinTargetPercent!.Value));
        var uploader = Assert.Single(result.Uploaders);
        Assert.Equal((4, 1, 25), (uploader.Uploaded, uploader.Rejected, uploader.RejectedPercent));

        var orders = (await Orders(db, ProductivityDirection.Outward)).Items;
        Assert.Equal("Awaiting Loading Completed", orders.Single(o => o.ReferenceNumber == "PICK-3").Status);
        // Late: closed over target, and the open order already older than the target.
        var late = (await Orders(db, ProductivityDirection.Outward, ProductivityOrderFilter.Late)).Items;
        Assert.Equal(["PICK-2", "PICK-3"], late.Select(o => o.ReferenceNumber).OrderBy(r => r));

        var onlyP2 = await Analyse(db, ProductivityDirection.Outward, "p2@x.com");
        Assert.Equal(2, onlyP2.Kpis.Uploaded);
        Assert.Equal("p2@x.com", Assert.Single(onlyP2.Pickers).UserName);
        Assert.Empty(onlyP2.Completers);

        // Pickers only: a supervisor who also picked drops out, and the shares are of what the pickers picked.
        Task<ProductivityAnalysisDto> PickersOnly(string p2Role, string? user = null) => new GetProductivityAnalysisHandler(db, new Accounts(p2Role), Now)
            .Handle(new GetProductivityAnalysisQuery(ProductivityDirection.Outward, new DateOnly(2026, 8, 1), new DateOnly(2026, 11, 30), null, user, PickerRoleOnly: true), default);
        var only = Assert.Single((await PickersOnly("Floor Supervisor")).Pickers);
        Assert.Equal(("p1@x.com", 17m, 100m), (only.UserName, only.Boxes, only.SharePercent));
        Assert.Equal(45.9m, Assert.Single((await PickersOnly("Pickers", "p1@x.com")).Pickers).SharePercent);   // 17 of 37, not of p1's orders only
    }

    [Fact]
    public async Task Outward_ShortPickIsStillKnownAfterTheListIsCompleted()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        db.StockBatches.Add(new StockBatch { MaterialId = seed.Materials[0].Id, PalletPositionId = seed.Positions[0].Id, MfgMonth = 202610, QuantityBoxes = 30 });
        await db.SaveChangesAsync();
        await new PostingSubmitPulloutHandler(db, new PulloutAllocationService(db), TestServices.Posting(db), TestServices.Uow(db), new SvcClock(), new SvcUser())
            .Handle(new SubmitPulloutCommand([new SubmitPulloutLine(40000001, 20)], WarehouseId: 1), default);
        var order = await db.PulloutTransactions.SingleAsync();
        order.UploadHash ??= "test";
        await db.SaveChangesAsync();
        var pick = await db.PulloutPicks.AsNoTracking().SingleAsync();
        await new ConfirmPulloutPickHandler(db, TestServices.Posting(db), new Allow(), new SvcClock(), new SvcUser()).Handle(new ConfirmPulloutPickCommand(pick.Id, 12), default);
        await new ConfirmPulloutPicklistHandler(db, TestServices.Posting(db), TestServices.Uow(db), new Allow(), new SvcClock(), new SvcUser())
            .Handle(new ConfirmPulloutPicklistCommand(order.Id), default);
        Assert.Equal(12, db.PulloutPicks.AsNoTracking().Single().QuantityBoxes); // the plan is overwritten on the pick itself

        var result = await new GetProductivityAnalysisHandler(db, new Accounts(), new Clock(DateTimeOffset.UtcNow))
            .Handle(new GetProductivityAnalysisQuery(ProductivityDirection.Outward, new DateOnly(2020, 1, 1), new DateOnly(2030, 1, 1)), default);

        Assert.Equal(1, result.Kpis.Completed);
        Assert.Equal(1, Assert.Single(result.Pickers).ShortPicks);
    }

    [Fact]
    public async Task Inward_EndsWhenUnloadingCompletedIsPressed_NotWhenEverythingIsSubmitted()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        await new PostingSubmitInwardHandler(
                db, TestServices.Placement(db, new PalletAllocationService(db, new SvcClock())), TestServices.Uow(db), new SvcClock(), new SvcUser())
            .Handle(new SubmitInwardCommand([new SubmitInwardLine(40000001, 30, "OCT|2026")], WarehouseId: 1), default);
        var grn = await db.InwardTransactions.SingleAsync();
        var row = await db.InwardPutaways.AsNoTracking().SingleAsync();
        async Task<ProductivityOrderDto> Row() => Assert.Single((await new GetProductivityOrdersHandler(db, new Accounts(), new Clock(DateTimeOffset.UtcNow))
            .Handle(new GetProductivityOrdersQuery(ProductivityDirection.Inward, new DateOnly(2020, 1, 1), new DateOnly(2030, 1, 1)), default)).Items);

        // Posted on upload: the rows carry a confirmation stamp from the upload itself, which is nobody's put-away.
        var uploaded = await Row();
        Assert.Equal(("Waiting to start", 0, 1), (uploaded.Status, uploaded.SubmittedItems, uploaded.Items));

        await new PickerPlaceInwardPutawayHandler(db, TestServices.Posting(db), TestServices.Git(db), TestServices.Uow(db), new Allow(), new SvcUser(), new SvcClock())
            .Handle(new PickerPlaceInwardPutawayCommand(row.Id, 30, "OCT|2026", row.PalletPositionId, null), default);
        var submitted = await Row();
        Assert.Equal(("Awaiting Unloading Completed", (DateTimeOffset?)null), (submitted.Status, submitted.CompletedAt));

        await new ConfirmPickerPutawayHandler(db, new Allow(), TestServices.Posting(db), new SvcClock(), new SvcUser())
            .Handle(new ConfirmPickerPutawayCommand(grn.Id), default);

        var completed = await Row();
        var logged = db.ActivityLogs.AsNoTracking().Where(a => a.EntityName == "InwardPutaway" && a.NewValuesJson!.Contains("\"IsExcludedLocked\":true")).ToList();
        Assert.Equal("Completed", completed.Status);
        Assert.Equal(Assert.Single(logged).OccurredAt, completed.CompletedAt);
        Assert.Equal("test@godrejwms.local", completed.CompletedBy); // the user the audit log recorded
        Assert.Equal(30, completed.Boxes);
    }

    [Fact]
    public async Task Inward_IgnoresRowsTakenByAPullout_AndCountsTheOlderSupervisorConfirm()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        InwardTransaction Grn(string reference, params InwardPutaway[] rows)
        {
            var line = new InwardTransactionLine { MaterialId = seed.Materials[0].Id, MfgMonth = 202610, RequestedQuantityBoxes = 10 };
            foreach (var row in rows) line.Putaways.Add(row);
            return new InwardTransaction { ReferenceNumber = reference, WarehouseId = 1, CreatedAt = Start, CreatedByUserId = "u-up", Lines = { line } };
        }

        InwardPutaway Row(string user, int minutes) => new()
        {
            PalletPositionId = seed.Positions[0].Id, QuantityBoxes = 5, IsConfirmed = true, ConfirmedByUserName = user, ConfirmedAt = Start.AddMinutes(minutes)
        };

        var reserved = Row("sup@x.com", 5);
        reserved.ExcludedLocation = "PICK-RESERVED";
        reserved.IsPickerPlaced = true;
        reserved.IsExcludedLocked = true;
        var picked = Row("p1@x.com", 45);
        picked.IsPickerPlaced = true;
        var open = Grn("GRN-OPEN", reserved, picked);
        open.PostedAt = Start;
        var older = Grn("GRN-OLD", Row("sup@x.com", 90), Row("sup@x.com", 100));   // confirmed row by row on the Goods Receipt screen
        db.InwardTransactions.AddRange(open, older);
        await db.SaveChangesAsync();

        var orders = (await Orders(db, ProductivityDirection.Inward)).Items;

        var openRow = orders.Single(o => o.ReferenceNumber == "GRN-OPEN");
        Assert.Equal((1, 1, "Awaiting Unloading Completed"), (openRow.Items, openRow.SubmittedItems, openRow.Status));
        var olderRow = orders.Single(o => o.ReferenceNumber == "GRN-OLD");
        Assert.Equal(("Completed", "Sam Super", 100d), (olderRow.Status, olderRow.CompletedBy, olderRow.Tat!.ElapsedMinutes));
    }

    [Fact]
    public async Task Outward_AnOrderWithNothingAllocated_IsNotCountedAsOpenOrLate()
    {
        using var db = TestDbContextFactory.Create();
        await SeedAsync(db);
        db.PulloutTransactions.Add(new PulloutTransaction { ReferenceNumber = "PICK-EMPTY", WarehouseId = 1, CreatedAt = Start, UploadHash = "e", IsConfirmed = true });
        await db.SaveChangesAsync();

        var kpis = (await Analyse(db, ProductivityDirection.Outward)).Kpis;

        Assert.Equal((1, 0, 1), (kpis.Uploaded, kpis.Open, kpis.NotRequired));
        Assert.Empty((await Orders(db, ProductivityDirection.Outward, ProductivityOrderFilter.Late)).Items);
    }

    [Fact]
    public async Task Materials_GroupDestinationsAndAopCodes_LeavingOutRejectedOrders()
    {
        using var db = TestDbContextFactory.Create();
        var seed = await SeedAsync(db);
        var position = seed.Positions[0].Id;
        var first = Pullout("PICK-1", Start, seed.Materials[0].Id, position, (null, 0, 10, 0));
        first.Lines.Single().PlantName = "Pune";
        first.Lines.Add(new PulloutTransactionLine { MaterialId = seed.Materials[1].Id, RequestedQuantityBoxes = 5, PickedQuantityBoxes = 5 }); // blank: the order's first
        var second = Pullout("PICK-2", Start, seed.Materials[1].Id, position, (null, 0, 25, 0));
        second.Lines.Single().PlantName = " PUNE ";
        second.ConfirmedAt = Start.AddHours(1);
        var third = Pullout("PICK-3", Start, seed.Materials[0].Id, position, (null, 0, 4, 0));
        third.Lines.Single().PlantName = null;
        var rejected = Pullout("PICK-4", Start, seed.Materials[0].Id, position, (null, 0, 99, 0));
        rejected.IsRejected = true;
        db.PulloutTransactions.AddRange(first, second, third, rejected);
        db.InwardTransactions.Add(new InwardTransaction
        {
            ReferenceNumber = "GRN-1", WarehouseId = 1, CreatedAt = Start,
            Lines = { new InwardTransactionLine { MaterialId = seed.Materials[1].Id, MfgMonth = 202610, RequestedQuantityBoxes = 12 } },
            UnsavedLines = { new InwardUnsavedLine { CodeText = "999", QuantityBoxes = 3, Reason = "Unknown" } }
        });
        await db.SaveChangesAsync();

        var result = await new GetProductivityMaterialsHandler(db, Now)
            .Handle(new GetProductivityMaterialsQuery(new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 27)), default);

        Assert.Equal(44, result.Destinations.TotalBoxes);
        Assert.Equal(["Pune", "Not specified"], result.Destinations.Slices.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
        var pune = result.Destinations.Slices[0];
        Assert.Equal((40m, 90.9m, 2, 2, 15m), (pune.Boxes, pune.Percent, pune.Orders, pune.Materials, pune.PendingBoxes));
        Assert.Equal(["AIR CARE", "HIT CHALK"], result.AopOutward.Slices.Select(s => s.Name));
        Assert.Equal((30m, 14m), (result.AopOutward.Slices[0].Boxes, result.AopOutward.Slices[1].Boxes));
        var inward = Assert.Single(result.AopInward.Slices);
        Assert.Equal(("AIR CARE", 12m, 40000002L), (inward.Name, inward.Boxes, inward.TopMaterials[0].MaterialNumber));
        Assert.Equal(3, result.UnsavedInwardBoxes);

        var analysis = await Analyse(db, ProductivityDirection.Outward);
        var workbook = ProductivityExport.Build(analysis, (await Orders(db, ProductivityDirection.Outward)).Items, result, "All", "All users");
        Assert.NotEmpty(new ClosedXmlExcelService().WriteSheets(workbook));
        Assert.Equal(["Summary", "Pickers", "Completed By", "Uploaders", "Orders", "Destinations", "AOP Inward", "AOP Outward", "AOP Materials"],
            workbook.Select(s => s.Name));
    }

    [Fact]
    public async Task AUserSeesOnlyTheirWarehouses()
    {
        var name = Guid.NewGuid().ToString();
        using (var db = TestDbContextFactory.Create(name))
        {
            var seed = await SeedAsync(db);
            var here = Pullout("PICK-1", Start, seed.Materials[0].Id, seed.Positions[0].Id, (null, 0, 1, 0));
            var there = Pullout("PICK-2", Start, seed.Materials[0].Id, seed.Positions[0].Id, (null, 0, 1, 0));
            there.WarehouseId = 2;
            db.PulloutTransactions.AddRange(here, there);
            db.UserWarehouses.Add(new UserWarehouse { UserId = "lm", WarehouseId = 2 });
            await db.SaveChangesAsync();
        }

        using var scoped = TestDbContextFactory.CreateAs(name, "lm", KnownRoles.LogisticManager);
        var result = await Analyse(scoped, ProductivityDirection.Outward);

        Assert.Equal(1, result.Kpis.Uploaded);
        Assert.Equal("PICK-2", Assert.Single((await Orders(scoped, ProductivityDirection.Outward)).Items).ReferenceNumber);
    }

    [Fact]
    public async Task Settings_AreSaved_UsedAndValidated()
    {
        using var db = TestDbContextFactory.Create();
        await SeedAsync(db);
        var command = new SaveProductivitySettingsCommand(8 * 60, 20 * 60, 0, "UTC", 60, 120);
        Assert.True(new SaveProductivitySettingsValidator().Validate(command).IsValid);
        await new SaveProductivitySettingsHandler(db, Now, new SvcUser()).Handle(command, default);

        var result = await Analyse(db, ProductivityDirection.Outward);

        Assert.Equal((8 * 60, "UTC", 120), (result.Settings.ShiftStartMinutes, result.Settings.TimeZoneId, result.TargetMinutes));
        Assert.False(new SaveProductivitySettingsValidator().Validate(command with { WeeklyOffMask = 127 }).IsValid);
        Assert.False(new SaveProductivitySettingsValidator().Validate(command with { TimeZoneId = "Nowhere/Here" }).IsValid);
        Assert.False(new SaveProductivitySettingsValidator().Validate(command with { InwardTargetMinutes = 0 }).IsValid);
    }

    [Theory]
    [InlineData(typeof(GetProductivityAnalysisQuery))]
    [InlineData(typeof(GetProductivityOrdersQuery))]
    [InlineData(typeof(GetProductivityMaterialsQuery))]
    [InlineData(typeof(SaveProductivitySettingsCommand))]
    public void EveryRequestNeedsTheProductivityPermission(Type request)
    {
        var rule = Assert.Single(request.GetCustomAttributes<RequiresPermissionAttribute>());
        Assert.Equal([PermissionKeys.Reports.Productivity], rule.AnyOf);
        Assert.Contains(PermissionKeys.Reports.Productivity, PermissionKeys.All);
    }
}
