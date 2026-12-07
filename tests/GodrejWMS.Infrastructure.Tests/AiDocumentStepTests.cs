using System.Text.Json;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Inward.Commands;
using GodrejWMS.Application.Features.Inward.Dtos;
using GodrejWMS.Application.Features.Pullout.Commands;
using GodrejWMS.Application.Features.Pullout.Dtos;
using GodrejWMS.Application.Features.Regions.Commands;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.States.Commands;
using GodrejWMS.Domain.Entities;
using MediatR;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

public class AiDocumentStepTests
{
    /// <summary>Records every command it is given and answers with a ready-made response.</summary>
    private sealed class Recorder(Func<object, object?>? answer = null) : ISender
    {
        public List<object> Sent { get; } = [];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            return Task.FromResult((TResponse)(answer?.Invoke(request) ?? (typeof(TResponse) == typeof(int) ? 1 : default(TResponse))!));
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static async Task<(AiStepContext Ctx, Recorder Sender, GodrejWMS.Infrastructure.Persistence.AppDbContext Db)> SetupAsync(Func<object, object?>? answer = null)
    {
        var db = TestDbContextFactory.Create();
        db.Warehouses.Add(new Warehouse { Code = "W1", Name = "Main warehouse" });
        await db.SaveChangesAsync();
        var sender = new Recorder(answer);
        return (new AiStepContext(sender, db), sender, db);
    }

    private static InwardResultDto Result(string reference = "GRN-1") =>
        new(1, reference, DateTimeOffset.UtcNow, [new InwardLineResultDto(40063613, "x", "NOV|2026", 100, 80, default, null, [])]);

    [Fact]
    public async Task CreateInward_ParsesLines_ResolvesTheOnlyWarehouse_AndBuildsTheRealCommand()
    {
        var (ctx, sender, _) = await SetupAsync(_ => Result());

        var label = await AiPlanSteps.Find("create_inward")!.Run(ctx, Args("""{"lines":"40063613:100:NOV|2026; 40063700 : 50 : NOV|2026","vehicle_number":"MH12AB1234"}"""), default);

        var cmd = Assert.IsType<SubmitInwardCommand>(Assert.Single(sender.Sent));
        Assert.Equal(2, cmd.Lines.Count);
        Assert.Equal((40063613L, 100m, "NOV|2026"), (cmd.Lines[0].MaterialCode, cmd.Lines[0].QuantityBoxes, cmd.Lines[0].MfgMonthText));
        Assert.Equal(40063700, cmd.Lines[1].MaterialCode);
        Assert.Equal("MH12AB1234", cmd.VehicleNumber);
        Assert.Contains("GRN-1", label);
        Assert.Contains("80 of 100", label);
    }

    [Theory]
    [InlineData("40063613:100")]              // PKM missing
    [InlineData("abc:100:NOV|2026")]          // not a material number
    [InlineData("40063613:10.5:NOV|2026")]    // not whole boxes
    [InlineData("40063613:0:NOV|2026")]       // zero boxes
    [InlineData("")]
    public async Task CreateInward_RefusesMalformedLines_AndSendsNothing(string lines)
    {
        var (ctx, sender, _) = await SetupAsync(_ => Result());

        await Assert.ThrowsAsync<ArgumentException>(() => AiPlanSteps.Find("create_inward")!.Run(ctx, Args(JsonSerializer.Serialize(new { lines })), default));

        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Warehouse_MustBeNamed_WhenTheUserHasSeveral_AndMustBeOneOfTheirs()
    {
        var (ctx, sender, db) = await SetupAsync(_ => Result());
        db.Warehouses.Add(new Warehouse { Code = "W2", Name = "Second" });
        await db.SaveChangesAsync();
        var step = AiPlanSteps.Find("create_inward_no_pkm")!;

        var ask = await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"lines":"40063613:10"}"""), default));
        Assert.Contains("Which warehouse", ask.Message);
        var wrong = await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"lines":"40063613:10","warehouse":"NOPE"}"""), default));
        Assert.Contains("not found", wrong.Message);

        await step.Run(ctx, Args("""{"lines":"40063613:10","warehouse":"second"}"""), default);
        Assert.IsType<SubmitInwardWithoutPkmCommand>(Assert.Single(sender.Sent));
    }

    [Fact]
    public async Task CreatePullout_BuildsTheOrder_AsPending()
    {
        var (ctx, sender, _) = await SetupAsync(_ => new PulloutResultDto("PICK-9", DateTimeOffset.UtcNow, []));

        var label = await AiPlanSteps.Find("create_pullout")!.Run(ctx, Args("""{"lines":"40063613:100;40063700:50"}"""), default);

        var cmd = Assert.IsType<SubmitPulloutCommand>(Assert.Single(sender.Sent));
        Assert.Equal(2, cmd.Lines.Count);
        Assert.Null(cmd.ConfirmedPreview);               // saved as pending: confirming is a separate, explicit step
        Assert.Contains("pending confirmation", label);
    }

    [Fact]
    public async Task CreateState_NeedsItsRegion_AndUsesItsId()
    {
        var (ctx, sender, db) = await SetupAsync();
        var step = AiPlanSteps.Find("create_state")!;

        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"code":"MH","name":"Maharashtra","region_code":"WEST"}"""), default));
        Assert.Empty(sender.Sent);

        db.Regions.Add(new Region { Code = "WEST", Name = "West" });
        await db.SaveChangesAsync();
        var regionId = db.Regions.Single().Id;
        await step.Run(ctx, Args("""{"code":"MH","name":"Maharashtra","region_code":"west"}"""), default);   // case-insensitive

        var cmd = Assert.IsType<CreateStateCommand>(Assert.Single(sender.Sent));
        Assert.Equal(regionId, cmd.RegionId);
    }

    [Fact]
    public async Task RejectInward_FindsTheGrnByReference_AndRefusesAnUnknownOne()
    {
        var (ctx, sender, db) = await SetupAsync(_ => Result());
        var step = AiPlanSteps.Find("reject_inward")!;
        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"reference":"GRN-404","reason":"x"}"""), default));

        db.InwardTransactions.Add(new InwardTransaction { ReferenceNumber = "GRN-7", WarehouseId = db.Warehouses.First().Id });
        await db.SaveChangesAsync();
        var id = db.InwardTransactions.Single().Id;
        await step.Run(ctx, Args("""{"reference":"GRN-7","reason":"wrong vendor"}"""), default);

        var cmd = Assert.IsType<RejectInwardCommand>(Assert.Single(sender.Sent));
        Assert.Equal((id, "wrong vendor"), (cmd.TransactionId, cmd.Reason));
    }

    [Fact]
    public async Task RejectPullout_PassesTheReferenceAndReason()
    {
        var (ctx, sender, _) = await SetupAsync(_ => MediatR.Unit.Value);

        await AiPlanSteps.Find("reject_pullout")!.Run(ctx, Args("""{"reference":"PICK-5","reason":"customer cancelled"}"""), default);

        var cmd = Assert.IsType<RejectPulloutCommand>(Assert.Single(sender.Sent));
        Assert.Equal(("PICK-5", "customer cancelled"), (cmd.ReferenceNumber, cmd.Reason));
    }

    [Fact]
    public async Task AopLocationPreference_ResolvesTheAopAndBothLocations()
    {
        var (ctx, sender, db) = await SetupAsync();
        var step = AiPlanSteps.Find("create_aop_location_preference")!;
        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"aop_code":"FAN","from_location":"A-01-01","to_location":"A-01-05"}"""), default));

        db.AopDescriptions.Add(new AopDescription { Code = "FAN" });
        var rack = new Rack { Code = "A", Columns = 5, Levels = 1, ShelfLengthMm = 2000, ShelfWidthMm = 2500, ShelfHeightMm = 3600 };
        rack.PalletPositions.Add(new PalletPosition { Column = 1, Level = 1, LocationCode = "A-01-01", MaxPallets = 1 });
        rack.PalletPositions.Add(new PalletPosition { Column = 5, Level = 1, LocationCode = "A-05-01", MaxPallets = 1 });
        db.Racks.Add(rack);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"aop_code":"fan","from_location":"A-01-01","to_location":"Z-99-99"}"""), default));
        Assert.Empty(sender.Sent);

        await step.Run(ctx, Args("""{"aop_code":"fan","from_location":"A-01-01","to_location":"A-05-01"}"""), default);

        var cmd = Assert.IsType<GodrejWMS.Application.Features.AopDescriptionLocationPreferences.Commands.CreateAopDescriptionLocationPreferenceCommand>(Assert.Single(sender.Sent));
        Assert.Equal(db.AopDescriptions.Single().Id, cmd.AopDescriptionId);
        Assert.Equal(db.PalletPositions.Single(p => p.LocationCode == "A-01-01").Id, cmd.FromPalletPositionId);
        Assert.Equal(db.PalletPositions.Single(p => p.LocationCode == "A-05-01").Id, cmd.ToPalletPositionId);
    }

    [Fact]
    public async Task ScheduleCycleCount_RejectsUnreadableDatesAndUnknownWarehouses_BeforeSendingAnything()
    {
        var (ctx, sender, _) = await SetupAsync();
        var step = AiPlanSteps.Find("schedule_cycle_count")!;

        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"warehouse":"W1","racks":"A,B","from":"tomorrow-ish","to":"2026-12-06 18:00"}"""), default));
        await Assert.ThrowsAsync<ArgumentException>(() => step.Run(ctx, Args("""{"warehouse":"NOPE","racks":"A","from":"2026-12-05 09:00","to":"2026-12-06 18:00"}"""), default));

        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task PickerBrands_NeedTheUserLookup_AndNeverGuess()
    {
        var (ctx, sender, _) = await SetupAsync();   // no user service in this context

        await Assert.ThrowsAsync<ArgumentException>(() => AiPlanSteps.Find("set_picker_brands")!.Run(ctx, Args("""{"picker":"picker1@x.com","brand_codes":"GFAN"}"""), default));

        Assert.Empty(sender.Sent);
    }
}
