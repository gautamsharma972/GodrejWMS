using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Features.Materials.Commands;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Commands;
using MediatR;
using Xunit;

namespace GodrejWMS.Application.Tests;

public class AiImportServiceTests
{
    /// <summary>Behaves like the real unit of work: a block that throws is rolled back, one that returns is committed.</summary>
    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int Committed { get; private set; }
        public int RolledBack { get; private set; }

        public async Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken = default)
        {
            try { var r = await action(cancellationToken); Committed++; return r; }
            catch { RolledBack++; throw; }
        }

        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) =>
            ExecuteInTransactionAsync<bool>(async ct => { await action(ct); return true; }, cancellationToken);
    }

    private sealed class FakeSender(ImportMaterialsResult result) : ISender
    {
        public int Sent { get; private set; }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Sent++;
            return Task.FromResult((TResponse)(object)(request is ImportMaterialsFromExcelCommand ? result : throw new NotSupportedException()));
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Preview_RunsTheRealImport_ButAlwaysRollsBack()
    {
        var uow = new FakeUnitOfWork();
        var sender = new FakeSender(new ImportMaterialsResult(2, 1, ["Row 5: Brand Code 'X' is not active in the Brand master."]));

        var preview = await new AiImportService(sender, uow, null!).PreviewAsync(AiImportKind.Materials, [1], null, default);

        Assert.Equal(1, sender.Sent);
        Assert.Equal(1, uow.RolledBack);
        Assert.Equal(0, uow.Committed);
        Assert.True(preview.CanConfirm);
        Assert.Equal(1, preview.Problems);
        Assert.Contains("Would add 2", preview.Lines[0]);
        Assert.Contains("Brand Code 'X'", preview.Lines[1]);
    }

    [Fact]
    public async Task Commit_RunsTheImportForReal_WithoutAnyRollbackWrapper()
    {
        var uow = new FakeUnitOfWork();
        var sender = new FakeSender(new ImportMaterialsResult(2, 0, []));

        var done = await new AiImportService(sender, uow, null!).CommitAsync(AiImportKind.Materials, [1], null, default);

        Assert.Equal(1, sender.Sent);
        Assert.Equal(0, uow.RolledBack);
        Assert.Contains("Added 2", done.Lines[0]);
    }

    [Fact]
    public async Task NothingToImport_CannotBeConfirmed()
    {
        var preview = await new AiImportService(new FakeSender(new ImportMaterialsResult(0, 0, ["Row 2: Material Number is required."])), new FakeUnitOfWork(), null!)
            .PreviewAsync(AiImportKind.Materials, [1], null, default);

        Assert.False(preview.CanConfirm);
    }

    private sealed class Actions : IAiActionStore
    {
        public Dictionary<string, (string User, AiPendingAction A)> Items { get; } = [];
        public string Create(string userId, AiPendingAction action) { Items["a1"] = (userId, action); return "a1"; }
        public AiPendingAction? Take(string userId, string id)
        {
            if (!Items.TryGetValue(id, out var e) || e.User != userId) return null;
            Items.Remove(id);
            return e.A;
        }

        public void Discard(string userId, string id) => Take(userId, id);
    }

    private sealed class Uploads : IAiUploadStore
    {
        public string Put(string userId, string fileName, byte[] bytes) => "u1";
        public AiUpload? Get(string userId, string id) => new("f.xlsx", [1, 2]);
    }

    private sealed class Imports : IAiImportService
    {
        public int Commits { get; private set; }
        public Task<IReadOnlyList<string>> ListMastersAsync(string kind, string? search, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiImportPreview> PreviewAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiImportPreview> CommitAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct)
        {
            Commits++;
            return Task.FromResult(new AiImportPreview("Done", ["saved"], 0, true));
        }
    }

    private sealed class User(string? id) : ICurrentUserService
    {
        public string? UserId { get; } = id;
        public string? UserName => "t";
        public bool IsInRole(string role) => false;
        public IReadOnlyList<string> Roles => [];
    }

    [Fact]
    public async Task Confirm_RunsTheImportOnce_ThenTheActionIsGone()
    {
        var actions = new Actions();
        var id = actions.Create("u1", new AiPendingAction(AiImportKind.Materials, "u1", null, "t"));
        var imports = new Imports();
        var handler = new ConfirmAiActionHandler(actions, new Uploads(), imports, new User("u1"), new AiToolboxTests.FakeActionLog());

        await handler.Handle(new ConfirmAiActionCommand(id), default);

        Assert.Equal(1, imports.Commits);
        await Assert.ThrowsAsync<GodrejWMS.Application.Common.Exceptions.AiAssistantUnavailableException>(() => handler.Handle(new ConfirmAiActionCommand(id), default));
        Assert.Equal(1, imports.Commits);
    }

    [Fact]
    public async Task Confirm_ByAnotherUser_DoesNothing()
    {
        var actions = new Actions();
        var id = actions.Create("u1", new AiPendingAction(AiImportKind.Materials, "u1", null, "t"));
        var imports = new Imports();

        await Assert.ThrowsAsync<GodrejWMS.Application.Common.Exceptions.AiAssistantUnavailableException>(
            () => new ConfirmAiActionHandler(actions, new Uploads(), imports, new User("u2"), new AiToolboxTests.FakeActionLog()).Handle(new ConfirmAiActionCommand(id), default));

        Assert.Equal(0, imports.Commits);
        Assert.Single(actions.Items);   // still there for the rightful user
    }

    // ---- plans ----

    /// <summary>Records the order commands arrive in; the creates return ids, the material check finds nothing to resolve (db is not used here).</summary>
    private sealed class PlanSender(string? failOnType = null) : ISender
    {
        public List<string> Order { get; } = [];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var name = request.GetType().Name;
            Order.Add(name);
            if (failOnType == name)
                throw new GodrejWMS.Application.Common.Exceptions.ValidationException([new FluentValidation.Results.ValidationFailure("Brand", "Select an active Brand from the master.")]);
            object result = request switch
            {
                GodrejWMS.Application.Features.Pullout.Commands.ConfirmPulloutCommand c => new GodrejWMS.Application.Features.Pullout.Dtos.PulloutResultDto(c.ReferenceNumber, DateTimeOffset.UtcNow, []),
                IRequest<Unit> => Unit.Value,
                _ => Order.Count,
            };
            return Task.FromResult((TResponse)result);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static System.Text.Json.JsonElement J(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();

    private static byte[] Steps(params AiPlanStepDto[] s) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(s, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

    private static AiPlanStepDto Brand(string code, string? description = null) => new("create_brand", J($$"""{"type":"create_brand","code":"{{code}}","description":{{(description is null ? "null" : "\"" + description + "\"")}}}"""));

    [Fact]
    public async Task Plan_RunsMastersFirst_AndPreviewIsRolledBack_WithANewMastersWarning()
    {
        var uow = new FakeUnitOfWork();
        var sender = new PlanSender();
        var file = Steps(new AiPlanStepDto("create_aop", J("""{"code":"FAN","description":"Fans"}""")), Brand("GFAN", "Godrej Fan"));

        var preview = await new AiImportService(sender, uow, null!).PreviewAsync(AiImportKind.Plan, file, null, default);

        Assert.Equal(["CreateBrandCommand", "CreateAopDescriptionCommand"], sender.Order);   // brand before AOP regardless of the order given
        Assert.Equal(1, uow.RolledBack);
        Assert.Equal(0, uow.Committed);
        Assert.True(preview.CanConfirm);
        Assert.Contains("2 shared master list entries", preview.Lines[0]);
        Assert.Contains("Will create brand 'GFAN'", preview.Lines[1]);
    }

    [Fact]
    public async Task Plan_Commit_RunsAllStepsInOneTransaction()
    {
        var uow = new FakeUnitOfWork();
        var sender = new PlanSender();

        var done = await new AiImportService(sender, uow, null!).CommitAsync(AiImportKind.Plan, Steps(Brand("GFAN")), null, default);

        Assert.Equal(1, uow.Committed);
        Assert.Equal(0, uow.RolledBack);
        Assert.Contains("Created brand 'GFAN'", done.Lines[1]);
    }

    [Fact]
    public async Task Plan_WhenAStepFails_NothingIsCommitted()
    {
        var uow = new FakeUnitOfWork();
        var failing = new PlanSender(failOnType: "CreateAopDescriptionCommand");
        var file = Steps(Brand("GFAN"), new AiPlanStepDto("create_aop", J("""{"code":"FAN"}""")));

        var ex = await Record.ExceptionAsync(() => new AiImportService(failing, uow, null!).CommitAsync(AiImportKind.Plan, file, null, default));

        var problem = Assert.IsType<ArgumentException>(ex);
        Assert.Contains("create", problem.Message);
        Assert.Contains("Select an active Brand", problem.Message);
        Assert.Equal(0, uow.Committed);
        Assert.Equal(1, uow.RolledBack);
    }

    [Fact]
    public async Task Plan_StockSteps_CarryAStockWarning()
    {
        var uow = new FakeUnitOfWork();
        var sender = new PlanSender();   // ConfirmPulloutCommand -> returns the fake result below
        var file = Steps(new AiPlanStepDto("confirm_pullout", J("""{"reference":"PO-1"}""")));

        var preview = await new AiImportService(sender, uow, null!).PreviewAsync(AiImportKind.Plan, file, null, default);

        Assert.Contains("STOCK", preview.Lines[0]);
    }

    [Fact]
    public void EveryStepType_IsUnique_NeedsAPermission_AndNamesItsRequiredFields()
    {
        Assert.Equal(AiPlanSteps.All.Count, AiPlanSteps.All.Select(d => d.Type).Distinct().Count());
        Assert.All(AiPlanSteps.All, d => { Assert.NotEmpty(d.AnyOfPermissions); Assert.Contains(d.Fields, f => f.Required); });
    }

    [Fact]
    public void RequiredNumbers_MustBeGivenAndAboveZero_UnlessZeroIsAllowed()
    {
        var material = AiPlanSteps.Find("create_material")!;
        var zeros = J("""{"material_number":1,"description":"x","brand_code":"b","aop_code":"a","design_type":"d","pack_size":0,"mrp_price":0,"length_mm":0,"width_mm":5,"height_mm":5,"net_weight_kg":0,"gross_weight_kg":5,"pallet_capacity_boxes":1,"movement_type_code":"m","season_code":"s"}""");

        var missing = AiPlanSteps.Missing(material, zeros);

        Assert.Contains("pack_size", missing);
        Assert.Contains("length_mm", missing);
        Assert.DoesNotContain("mrp_price", missing);        // a price of 0 is allowed
        Assert.DoesNotContain("net_weight_kg", missing);    // so is a net weight of 0
    }

    [Fact]
    public async Task Rejecting_CarriesAnIrreversibleWarning_AndAStockWarning()
    {
        var file = Steps(new AiPlanStepDto("reject_pullout", J("""{"reference":"PICK-1","reason":"duplicate order"}""")));

        var preview = await new AiImportService(new PlanSender(), new FakeUnitOfWork(), null!).PreviewAsync(AiImportKind.Plan, file, null, default);

        Assert.Contains(preview.Lines, l => l.Contains("IRREVERSIBLE"));
        Assert.Contains(preview.Lines, l => l.Contains("STOCK"));
        Assert.Contains("Will reject pullout PICK-1", string.Join(" ", preview.Lines));
    }

    [Fact]
    public void EveryDestructiveStep_RequiresAReason_AndSomeWarningFlag()
    {
        foreach (var def in AiPlanSteps.All.Where(d => d.Destructive))
        {
            Assert.Contains(def.Fields, f => f.Required && (f.Name is "reason" or "comment"));
        }

        // the steps that remove or reject things are flagged, so the confirmation card always warns
        Assert.All(new[] { "reject_inward", "reject_pullout", "reject_inventory_adjustment" }, t => Assert.True(AiPlanSteps.Find(t)!.Destructive, t));
    }

    [Fact]
    public void StockChangingSteps_AreAllFlagged()
    {
        Assert.All(new[] { "create_inward", "create_inward_no_pkm", "reject_inward", "reject_pullout", "move_stock", "change_putaway_location",
            "confirm_inward_putaway", "confirm_pullout", "submit_inventory_adjustment", "approve_inventory_adjustment", "fix_inward_line" },
            t => Assert.True(AiPlanSteps.Find(t)!.ChangesStock, t));
    }

    [Fact]
    public void MasterSteps_AreOrdered_SoAParentIsCreatedBeforeItsChildren()
    {
        int Rank(string t) => AiPlanSteps.Find(t)!.Rank;

        Assert.True(Rank("create_region") < Rank("create_state") && Rank("create_state") < Rank("create_city"));
        Assert.True(Rank("create_plant_type") < Rank("create_plant"));
        Assert.True(Rank("create_brand") < Rank("create_material") && Rank("create_aop") < Rank("create_material") && Rank("create_design_type") < Rank("create_material"));
    }
}

/// <summary>Rows pasted into the chat go through the same import commands as an uploaded file.</summary>
public class AiImportServicePasteTests
{
    private sealed class Uow : IUnitOfWork
    {
        public async Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default) => await action(ct);
        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default) => action(ct);
    }

    private sealed class Sender(Func<object, object> reply) : ISender
    {
        public List<object> Sent { get; } = [];
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            return Task.FromResult((TResponse)reply(request));
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static GodrejWMS.Application.Features.Pullout.Dtos.PulloutLineResultDto Line(long material, decimal asked, decimal picked, GodrejWMS.Domain.Enums.AllocationStatus status, string? remarks = null) =>
        new(material, "d", asked, picked, status, remarks, []);

    [Fact]
    public async Task PastedOutwardRows_UseThePasteCommand_AndAShortPickIsShownAsAProblem()
    {
        var sender = new Sender(_ => new GodrejWMS.Application.Features.Pullout.Dtos.PulloutResultDto("PICK-1", DateTimeOffset.UtcNow,
        [
            Line(40059327, 10, 10, GodrejWMS.Domain.Enums.AllocationStatus.Fulfilled),
            Line(40063613, 50, 20, GodrejWMS.Domain.Enums.AllocationStatus.Partial, "only 20 in stock"),
        ]));
        var paste = System.Text.Encoding.UTF8.GetBytes("Code\tDescription\tQty\n40059327\tA\t10\n40063613\tB\t50");

        var preview = await new AiImportService(sender, new Uow(), null!).PreviewAsync(AiImportKind.Pullout, paste, 1, default);

        var command = Assert.IsType<GodrejWMS.Application.Features.Pullout.Commands.ImportPulloutFromPasteCommand>(Assert.Single(sender.Sent));
        Assert.Contains("40063613", command.PastedText);
        Assert.True(preview.CanConfirm);
        Assert.Equal(1, preview.Problems);
        Assert.Contains(preview.Lines, l => l.Contains("Will create pullout PICK-1"));
        Assert.Contains(preview.Lines, l => l.Contains("asked 50") && l.Contains("can pick 20") && l.Contains("only 20 in stock"));
    }

    [Fact]
    public async Task ARealWorkbook_StillGoesThroughTheWorkbookCommand_NotThePasteOne()
    {
        var sender = new Sender(c => c is GodrejWMS.Application.Features.Pullout.Commands.ImportPulloutWorkbookCommand
            ? (IReadOnlyList<GodrejWMS.Application.Features.Pullout.Dtos.PulloutSheetImportOutcome>)[]
            : throw new NotSupportedException());
        var workbook = new byte[] { (byte)'P', (byte)'K', 3, 4 };

        await new AiImportService(sender, new Uow(), null!).PreviewAsync(AiImportKind.Pullout, workbook, 1, default);

        Assert.IsType<GodrejWMS.Application.Features.Pullout.Commands.ImportPulloutWorkbookCommand>(Assert.Single(sender.Sent));
    }
}
