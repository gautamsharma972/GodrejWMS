using System.Reflection;
using System.Text;
using System.Text.Json;
using GodrejWMS.Application.Common.Interfaces;
using GodrejWMS.Application.Common.Models;
using GodrejWMS.Application.Common.Permissions;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Application.Features.Reports.Commands;
using GodrejWMS.Application.Features.Reports.Core;
using MediatR;
using Xunit;

namespace GodrejWMS.Application.Tests;

/// <summary>The chat's tools are the security boundary: what the model may call, and what each call may return,
/// is decided by the signed-in user's permissions - never by what the model asks for.</summary>
public class AiToolboxTests
{
    private sealed class FakePermissions(params string[] granted) : IPermissionService
    {
        public Task<bool> HasPermissionAsync(string permissionKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(granted.Contains(permissionKey));
    }

    private sealed class FakeUser(string? id) : ICurrentUserService
    {
        public string? UserId { get; } = id;
        public string? UserName => "tester";
        public bool IsInRole(string role) => false;
        public IReadOnlyList<string> Roles => [];
    }

    private sealed class FakeStore : IAiDownloadStore
    {
        public Dictionary<string, (string User, AiDownload File)> Files { get; } = [];
        public string Put(string userId, string fileName, string contentType, byte[] bytes)
        {
            var id = "f" + (Files.Count + 1);
            Files[id] = (userId, new AiDownload(fileName, contentType, bytes));
            return id;
        }

        public AiDownload? Get(string userId, string id) => Files.TryGetValue(id, out var e) && e.User == userId ? e.File : null;
    }

    /// <summary>Returns three stock rows for any operational report and records every query it was asked to run.</summary>
    private sealed class FakeSender : ISender
    {
        public List<object> Sent { get; } = [];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            IReadOnlyList<ReportRow> rows =
            [
                new() { Warehouse = "W1", Reference = "A", Quantity = 5, Status = "Ok" },
                new() { Warehouse = "W1", Reference = "=HYPERLINK(\"x\")", Quantity = 7, Status = "Ok" },
                new() { Warehouse = "W2", Reference = "C", Quantity = 3, Status = "Ok" },
            ];
            object result = request is GetOperationalReportQuery
                ? new PaginatedList<ReportRow>(rows, rows.Count, 1, 200)
                : throw new NotSupportedException(request.GetType().Name);
            return Task.FromResult((TResponse)result);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>IExcelService has dozens of members; the toolbox only calls WriteTable.</summary>
    public class ExcelProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IExcelService.WriteTable) ? Encoding.UTF8.GetBytes("xlsx") : throw new NotSupportedException(targetMethod.Name);
    }

    private sealed class FakeImports(bool canConfirm = true) : IAiImportService
    {
        public List<(AiImportKind Kind, int? Warehouse)> Previews { get; } = [];
        public Task<AiImportPreview> PreviewAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct)
        {
            Previews.Add((kind, warehouseId));
            return Task.FromResult(new AiImportPreview("Inward upload", ["Sheet1: will create GRN-1 - ok", "   material 5: asked 10, placed 8 - no space"], 1, canConfirm));
        }

        public Task<AiImportPreview> CommitAsync(AiImportKind kind, byte[] file, int? warehouseId, CancellationToken ct) =>
            throw new InvalidOperationException("The toolbox must never save an import by itself.");

        public Task<IReadOnlyList<string>> ListMastersAsync(string kind, string? search, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(["GRN - Grand", "NXT - Next"]);
    }

    private sealed class FakeUploads : IAiUploadStore
    {
        public Dictionary<string, (string User, AiUpload File)> Files { get; } = [];
        public string Put(string userId, string fileName, byte[] bytes) { var id = "u" + (Files.Count + 1); Files[id] = (userId, new AiUpload(fileName, bytes)); return id; }
        public AiUpload? Get(string userId, string id) => Files.TryGetValue(id, out var e) && e.User == userId ? e.File : null;
    }

    private sealed class FakeActions : IAiActionStore
    {
        public Dictionary<string, (string User, AiPendingAction Action)> Pending { get; } = [];
        public string Create(string userId, AiPendingAction action) { var id = "a" + (Pending.Count + 1); Pending[id] = (userId, action); return id; }
        public AiPendingAction? Take(string userId, string id)
        {
            if (!Pending.TryGetValue(id, out var e) || e.User != userId) return null;
            Pending.Remove(id);
            return e.Action;
        }

        public void Discard(string userId, string id) => Take(userId, id);
    }

    private sealed class FakeWarehouses(params int[] ids) : IWarehouseAccessService
    {
        public Task<IReadOnlyList<WarehouseOption>> GetAccessibleWarehousesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WarehouseOption>>([.. ids.Select(i => new WarehouseOption(i, "W" + i, "Warehouse " + i))]);
        public Task<bool> HasAccessAsync(int warehouseId, CancellationToken ct = default) => Task.FromResult(ids.Contains(warehouseId));
    }

    public sealed class FakeActionLog : IAiActionLogger
    {
        public List<AiActionRecord> Records { get; } = [];
        public Task LogAsync(AiActionRecord record, CancellationToken cancellationToken) { Records.Add(record); return Task.CompletedTask; }
    }

    private static (AiToolbox Box, FakeSender Sender, FakeStore Store) Build(string userId, params string[] granted)
    {
        var (box, sender, store, _, _, _) = BuildFull(userId, new FakeImports(), [1], granted);
        return (box, sender, store);
    }

    private static (AiToolbox Box, FakeSender Sender, FakeStore Store, FakeImports Imports, FakeUploads Uploads, FakeActions Actions) BuildFull(
        string userId, FakeImports imports, int[] warehouses, params string[] granted)
    {
        var sender = new FakeSender();
        var store = new FakeStore();
        var uploads = new FakeUploads();
        var actions = new FakeActions();
        var excel = DispatchProxy.Create<IExcelService, ExcelProxy>();
        var box = new AiToolbox(sender, new FakePermissions(granted), excel, store, new FakeUser(userId), imports, uploads, actions, new FakeWarehouses(warehouses), new FakeActionLog());
        return (box, sender, store, imports, uploads, actions);
    }

    private static string Report(string name = "SkuStock") => JsonSerializer.Serialize(new { report = name });

    [Fact]
    public async Task NoPermissions_OffersNoTools()
    {
        var (box, _, _) = Build("u1", PermissionKeys.Users.View);
        Assert.Empty(await box.GetToolsAsync(default));
    }

    [Fact]
    public async Task ExportTool_IsOnlyOffered_WithExportPermission()
    {
        var (without, _, _) = Build("u1", PermissionKeys.Menu.ViewReports);
        var (with, _, _) = Build("u1", PermissionKeys.Menu.ViewReports, PermissionKeys.Reports.Export);

        Assert.DoesNotContain(await without.GetToolsAsync(default), t => t.Name == "export_file");
        Assert.Contains(await with.GetToolsAsync(default), t => t.Name == "export_file");
    }

    [Fact]
    public async Task RunReport_ForATargetOutsideTheRole_IsRefused_AndNothingRuns()
    {
        var (box, sender, _) = Build("u1", PermissionKeys.Menu.ViewReports);

        var result = await box.ExecuteAsync("run_report", Report("StockAgeing"), default);

        Assert.Contains("not available", result);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task RunReport_Allowed_ReturnsAResultIdAndRows()
    {
        var (box, sender, _) = Build("u1", PermissionKeys.Menu.ViewReports);

        var result = await box.ExecuteAsync("run_report", Report(), default);

        Assert.Single(sender.Sent);
        using var doc = JsonDocument.Parse(result);
        Assert.Equal("r1", doc.RootElement.GetProperty("result_id").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("total_rows").GetInt32());
    }

    [Fact]
    public async Task EmptyAndZeroOptionalArguments_AreNotTreatedAsFilters()
    {
        // Some models send every optional field filled in ("" and 0) rather than omitting it.
        var (box, sender, _) = Build("u1", PermissionKeys.Menu.ViewReports);

        var result = await box.ExecuteAsync("run_report",
            """{"report":"CurrentStock","search":"","location":"","zone":"","rack":"","design":"","status":"","reference":"","sku":0,"pkm":0,"from_date":"","to_date":""}""", default);

        var query = Assert.IsType<GetOperationalReportQuery>(Assert.Single(sender.Sent));
        Assert.Null(query.Filter.Sku);
        Assert.Null(query.Filter.Pkm);
        Assert.Null(query.Filter.Search);
        Assert.Null(query.Filter.Location);
        Assert.Null(query.Filter.From);
        Assert.DoesNotContain("Error", result);
        using var doc = JsonDocument.Parse(result);
        Assert.Empty(doc.RootElement.GetProperty("filters_applied").EnumerateObject());
    }

    [Fact]
    public async Task AppliedFilters_AreReportedBackToTheModel()
    {
        var (box, _, _) = Build("u1", PermissionKeys.Menu.ViewReports);

        var result = await box.ExecuteAsync("run_report", """{"report":"SkuStock","sku":1000234,"rack":"A"}""", default);

        using var doc = JsonDocument.Parse(result);
        var applied = doc.RootElement.GetProperty("filters_applied");
        Assert.Equal(1000234, applied.GetProperty("sku").GetInt64());
        Assert.Equal("A", applied.GetProperty("rack").GetString());
    }

    [Fact]
    public async Task ShowChart_SumsValuesPerLabel()
    {
        var (box, _, _) = Build("u1", PermissionKeys.Menu.ViewReports);
        await box.ExecuteAsync("run_report", Report(), default);

        await box.ExecuteAsync("show_chart",
            JsonSerializer.Serialize(new { result_id = "r1", title = "Boxes", chart = "bar", label_column = "Warehouse", value_column = "Quantity" }), default);

        var chart = Assert.Single(box.Attachments);
        Assert.Equal("bar", chart.Type);
        Assert.Equal([("W1", 12m), ("W2", 3m)], chart.Points!.Select(p => (p.Label, p.Value)));
    }

    [Fact]
    public async Task Reset_ClearsResultsAndAttachments_SoNextMessageStartsClean()
    {
        // The web app reuses one toolbox for a whole browser session, so each message must start empty.
        var (box, _, _) = Build("u1", PermissionKeys.Menu.ViewReports);
        await box.ExecuteAsync("run_report", Report(), default);
        await box.ExecuteAsync("show_table", JsonSerializer.Serialize(new { result_id = "r1", title = "x" }), default);
        Assert.Single(box.Attachments);

        box.Reset();

        Assert.Empty(box.Attachments);
        var stale = await box.ExecuteAsync("show_table", JsonSerializer.Serialize(new { result_id = "r1", title = "x" }), default);
        Assert.StartsWith("Error", stale);
        using var doc = JsonDocument.Parse(await box.ExecuteAsync("run_report", Report(), default));
        Assert.Equal("r1", doc.RootElement.GetProperty("result_id").GetString());
    }

    [Fact]
    public async Task UnknownResultId_ReturnsAnError_NotAnException()
    {
        var (box, _, _) = Build("u1", PermissionKeys.Menu.ViewReports);

        var result = await box.ExecuteAsync("show_table", JsonSerializer.Serialize(new { result_id = "r9", title = "x" }), default);

        Assert.StartsWith("Error", result);
        Assert.Empty(box.Attachments);
    }

    [Fact]
    public async Task Export_WithoutPermission_IsRefused_EvenIfTheModelCallsIt()
    {
        var (box, _, store) = Build("u1", PermissionKeys.Menu.ViewReports);
        await box.ExecuteAsync("run_report", Report(), default);

        var result = await box.ExecuteAsync("export_file", JsonSerializer.Serialize(new { result_id = "r1", format = "xlsx" }), default);

        Assert.StartsWith("Error", result);
        Assert.Empty(store.Files);
    }

    [Fact]
    public async Task Export_Csv_IsBoundToTheUser_AndNeutralisesFormulas()
    {
        var (box, _, store) = Build("u1", PermissionKeys.Menu.ViewReports, PermissionKeys.Reports.Export);
        await box.ExecuteAsync("run_report", Report(), default);

        await box.ExecuteAsync("export_file", JsonSerializer.Serialize(new { result_id = "r1", format = "csv", file_name = "stock" }), default);

        var attachment = Assert.Single(box.Attachments);
        Assert.Equal("download", attachment.Type);
        Assert.Equal("stock.csv", attachment.FileName);
        var file = store.Get("u1", attachment.DownloadId!);
        Assert.NotNull(file);
        Assert.Contains("'=HYPERLINK", Encoding.UTF8.GetString(file!.Bytes));
        Assert.Null(store.Get("someone-else", attachment.DownloadId!));
    }

    // ---- uploads from the chat ----

    private static string Preview(string uploadId, string kind = "inward_pkm", int? warehouse = null) =>
        JsonSerializer.Serialize(new { upload_id = uploadId, kind, warehouse_id = warehouse ?? 0 });

    [Fact]
    public async Task ImportTool_NeedsTheFeatureAndTheUsersOwnPermission()
    {
        var (noFeature, _, _, _, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Menu.ViewReports, PermissionKeys.Inward.Create);
        var (noPerm, _, _, _, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Menu.ViewReports, PermissionKeys.Ai.Imports);
        var (ok, _, _, _, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Menu.ViewReports, PermissionKeys.Ai.Imports, PermissionKeys.Inward.Create);

        Assert.DoesNotContain(await noFeature.GetToolsAsync(default), t => t.Name == "preview_import");
        Assert.DoesNotContain(await noPerm.GetToolsAsync(default), t => t.Name == "preview_import");
        Assert.Contains(await ok.GetToolsAsync(default), t => t.Name == "preview_import");
    }

    [Fact]
    public async Task ImportKinds_AreLimitedToWhatTheUserMayDoOnThePortal()
    {
        var (box, _, _, imports, uploads, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Inward.Create);
        var id = uploads.Put("u1", "m.xlsx", [1]);

        var result = await box.ExecuteAsync("preview_import", Preview(id, "materials"), default);

        Assert.StartsWith("Error", result);
        Assert.Empty(imports.Previews);
    }

    [Fact]
    public async Task Preview_SavesNothing_ShowsAConfirmCard_AndCreatesAPendingActionForTheUser()
    {
        var (box, _, _, imports, uploads, actions) = BuildFull("u1", new FakeImports(), [7], PermissionKeys.Ai.Imports, PermissionKeys.Inward.Create);
        var id = uploads.Put("u1", "grn.xlsx", [1, 2, 3]);

        var result = await box.ExecuteAsync("preview_import", Preview(id), default);

        Assert.Equal([(AiImportKind.InwardPkm, (int?)7)], imports.Previews);   // single warehouse is used automatically
        var card = Assert.Single(box.Attachments);
        Assert.Equal("confirm", card.Type);
        Assert.True(card.CanConfirm);
        Assert.Equal(1, card.TotalCount);
        var pending = Assert.Single(actions.Pending);
        Assert.Equal("u1", pending.Value.User);
        Assert.Equal(pending.Key, card.ActionId);
        Assert.Contains("NOTHING HAS BEEN SAVED", result);
    }

    [Fact]
    public async Task Preview_WithNothingUsable_CreatesNoPendingAction()
    {
        var (box, _, _, _, uploads, actions) = BuildFull("u1", new FakeImports(canConfirm: false), [1], PermissionKeys.Ai.Imports, PermissionKeys.Inward.Create);
        var id = uploads.Put("u1", "grn.xlsx", [1]);

        await box.ExecuteAsync("preview_import", Preview(id), default);

        Assert.Empty(actions.Pending);
        Assert.False(Assert.Single(box.Attachments).CanConfirm);
    }

    [Fact]
    public async Task Preview_OfAnotherUsersFile_IsNotFound()
    {
        var (box, _, _, imports, uploads, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Inward.Create);
        var id = uploads.Put("someone-else", "grn.xlsx", [1]);

        var result = await box.ExecuteAsync("preview_import", Preview(id), default);

        Assert.StartsWith("Error", result);
        Assert.Empty(imports.Previews);
    }

    [Fact]
    public async Task Preview_WithSeveralWarehouses_AsksWhichOne_AndRefusesOneTheyCannotUse()
    {
        var (box, _, _, imports, uploads, _) = BuildFull("u1", new FakeImports(), [1, 2], PermissionKeys.Ai.Imports, PermissionKeys.Inward.Create);
        var id = uploads.Put("u1", "grn.xlsx", [1]);

        Assert.Contains("which warehouse", await box.ExecuteAsync("preview_import", Preview(id), default));
        Assert.Contains("no access", await box.ExecuteAsync("preview_import", Preview(id, warehouse: 9), default));
        Assert.Empty(imports.Previews);

        await box.ExecuteAsync("preview_import", Preview(id, warehouse: 2), default);
        Assert.Equal(2, imports.Previews.Single().Warehouse);
    }

    // ---- creating a material by conversation ----

    private const string MaterialStep = """{"type":"create_material","material_number":4001234,"description":"Tile 600x600","brand_code":"GRN","aop_code":"A1","design_type":"PLAIN","pack_size":4,"mrp_price":450.5,"length_mm":600,"width_mm":600,"height_mm":10,"net_weight_kg":20,"gross_weight_kg":22,"pallet_capacity_boxes":40,"movement_type_code":"FastMoving","season_code":"Summer"}""";
    private static string PlanOf(params string[] steps) => "{\"steps\":[" + string.Join(",", steps) + "]}";

    [Fact]
    public async Task PlanTools_NeedTheFeatureAndMastersCreate()
    {
        var (without, _, _, _, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Menu.ViewReports);
        var (with, _, _, _, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Create);

        Assert.DoesNotContain(await without.GetToolsAsync(default), t => t.Name == "preview_plan");
        var tools = await with.GetToolsAsync(default);
        Assert.Contains(tools, t => t.Name == "preview_plan");
        Assert.Contains(tools, t => t.Name == "find_master_data");
        Assert.Contains(tools, t => t.Name == "preview_import");   // Masters.Create also covers the material Excel upload
    }

    [Fact]
    public async Task Plan_WithoutPermission_IsRefused()
    {
        var (box, _, _, imports, _, actions) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Inward.Create);

        var result = await box.ExecuteAsync("preview_plan", PlanOf(MaterialStep), default);

        Assert.StartsWith("Error", result);
        Assert.Empty(imports.Previews);
        Assert.Empty(actions.Pending);
    }

    [Fact]
    public async Task Plan_WithMissingOrZeroFields_AsksInsteadOfGuessing()
    {
        var (box, _, _, imports, _, actions) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Create);

        // a model that fills unknown numbers with 0, plus a brand step without its code
        var result = await box.ExecuteAsync("preview_plan", PlanOf(
            """{"type":"create_brand","description":"x"}""",
            """{"type":"create_material","material_number":4001234,"description":"Tile","brand_code":"GRN","aop_code":"A1","design_type":"PLAIN","pack_size":0,"mrp_price":0,"length_mm":0,"width_mm":0,"height_mm":0,"net_weight_kg":0,"gross_weight_kg":0,"pallet_capacity_boxes":0,"movement_type_code":"FastMoving","season_code":"Summer"}"""), default);

        Assert.StartsWith("Error", result);
        Assert.Contains("code", result);
        Assert.Contains("length_mm", result);
        Assert.Empty(imports.Previews);
        Assert.Empty(actions.Pending);
    }

    [Fact]
    public async Task Plan_WithMastersAndMaterial_ShowsOneConfirmCard_AndSavesNothing()
    {
        var (box, _, _, imports, uploads, actions) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Create);

        var result = await box.ExecuteAsync("preview_plan", PlanOf(
            """{"type":"create_brand","code":"GFAN","description":"Godrej Fan"}""",
            """{"type":"create_aop","code":"FAN","description":"Fans"}""",
            MaterialStep), default);

        Assert.Contains("NOTHING HAS BEEN SAVED", result);
        Assert.Equal(AiImportKind.Plan, imports.Previews.Single().Kind);
        var pending = Assert.Single(actions.Pending);
        Assert.Equal("u1", pending.Value.User);
        Assert.Equal(AiImportKind.Plan, pending.Value.Action.Kind);
        var stored = System.Text.Encoding.UTF8.GetString(uploads.Get("u1", pending.Value.Action.UploadId)!.Bytes);
        Assert.Contains("create_brand", stored);
        Assert.Contains("create_material", stored);
        Assert.Equal("confirm", Assert.Single(box.Attachments).Type);
    }

    [Fact]
    public async Task Plan_WithMoreThanTenSteps_IsRefused()
    {
        var (box, _, _, imports, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Create);

        var result = await box.ExecuteAsync("preview_plan", PlanOf(Enumerable.Repeat("""{"type":"create_brand","code":"X"}""", 11).ToArray()), default);

        Assert.StartsWith("Error", result);
        Assert.Empty(imports.Previews);
    }

    // ---- which steps a user may plan ----

    private static string StepTypes(IEnumerable<AiToolSpec> tools) =>
        tools.Single(t => t.Name == "preview_plan").SchemaJson;

    [Fact]
    public async Task Steps_AreOfferedPerPermission()
    {
        var (creator, _, _, _, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Create);
        var (editor, _, _, _, _, _) = BuildFull("u2", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Edit);
        var (supervisor, _, _, _, _, _) = BuildFull("u3", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Pullout.Confirm, PermissionKeys.Inward.Confirm);

        var c = StepTypes(await creator.GetToolsAsync(default));
        Assert.Contains("create_brand", c);
        Assert.DoesNotContain("update_material", c);
        Assert.DoesNotContain("confirm_pullout", c);

        var e = StepTypes(await editor.GetToolsAsync(default));
        Assert.Contains("update_material", e);
        Assert.DoesNotContain("create_brand", e);

        var s = StepTypes(await supervisor.GetToolsAsync(default));
        Assert.Contains("confirm_pullout", s);
        Assert.Contains("confirm_inward_putaway", s);
        Assert.DoesNotContain("create_material", s);
    }

    [Fact]
    public async Task Plan_WithAStepTheUserMayNotUse_IsRefused_EvenIfTheModelSendsIt()
    {
        var (box, _, _, imports, _, actions) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Create);

        var result = await box.ExecuteAsync("preview_plan", PlanOf("""{"type":"confirm_pullout","reference":"PO-1"}"""), default);

        Assert.StartsWith("Error", result);
        Assert.Contains("not available", result);
        Assert.Empty(imports.Previews);
        Assert.Empty(actions.Pending);
    }

    [Fact]
    public async Task EditStep_NeedsItsIdentifyingField()
    {
        var (box, _, _, imports, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Edit);

        var result = await box.ExecuteAsync("preview_plan", PlanOf("""{"type":"update_material","mrp_price":1200}"""), default);

        Assert.Contains("material_number", result);
        Assert.Empty(imports.Previews);
    }

    // ---- custom reports (aggregate) ----

    private static async Task<(AiToolbox Box, string Fetched)> FetchedAsync()
    {
        var (box, _, _) = Build("u1", PermissionKeys.Menu.ViewReports, PermissionKeys.Reports.Export);
        var fetched = await box.ExecuteAsync("run_report", Report(), default);
        return (box, fetched);
    }

    [Fact]
    public async Task Aggregate_GroupsAndSums_IntoANewResultThatCanBeCharted()
    {
        var (box, _) = await FetchedAsync();

        var result = await box.ExecuteAsync("aggregate", JsonSerializer.Serialize(new
        {
            result_id = "r1", title = "Boxes per warehouse", group_by = new[] { "Warehouse" },
            measures = new object[] { new { op = "sum", column = "Quantity" }, new { op = "count" } },
        }), default);

        using var doc = JsonDocument.Parse(result);
        Assert.Equal("r2", doc.RootElement.GetProperty("result_id").GetString());
        var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("W1", rows[0].GetProperty("Warehouse").GetString());           // largest first
        Assert.Equal("12", rows[0].GetProperty("sum of Quantity").GetString());
        Assert.Equal("2", rows[0].GetProperty("count").GetString());
        Assert.Equal("3", rows[1].GetProperty("sum of Quantity").GetString());

        await box.ExecuteAsync("show_chart", JsonSerializer.Serialize(new { result_id = "r2", title = "t", chart = "bar", label_column = "Warehouse", value_column = "sum of Quantity" }), default);
        Assert.Equal([("W1", 12m), ("W2", 3m)], Assert.Single(box.Attachments).Points!.Select(p => (p.Label, p.Value)));
    }

    [Fact]
    public async Task Aggregate_PerPerson_IsRefused_WithoutProductivityAccess_ButAllowedWithIt()
    {
        // Productivity analysis switched off (or not granted to the role) means the key is not granted: per-person counts must not be rebuilt from other reports.
        var (box, _) = await FetchedAsync();
        var args = JsonSerializer.Serialize(new { result_id = "r1", title = "Picks per user", group_by = new[] { "Status" }, measures = new object[] { new { op = "count" } } });
        var personArgs = args.Replace("Status", "Picked By");

        var refused = await box.ExecuteAsync("aggregate", personArgs, default);
        Assert.StartsWith("Error: per-person productivity", refused);
        Assert.DoesNotContain("rows", refused);

        var (allowed, _, _) = Build("u2", PermissionKeys.Menu.ViewReports, PermissionKeys.Reports.Productivity);
        await allowed.ExecuteAsync("run_report", Report(), default);
        Assert.DoesNotContain("per-person productivity", await allowed.ExecuteAsync("aggregate", personArgs, default));
    }

    [Fact]
    public async Task Aggregate_SupportsAverageMinMax_SortAscending_AndLimit()
    {
        var (box, _) = await FetchedAsync();

        var result = await box.ExecuteAsync("aggregate", JsonSerializer.Serialize(new
        {
            result_id = "r1", title = "x", group_by = new[] { "Status" },
            measures = new object[] { new { op = "avg", column = "Quantity" }, new { op = "max", column = "Quantity" }, new { op = "min", column = "Quantity" } },
        }), default);

        using var doc = JsonDocument.Parse(result);
        var row = doc.RootElement.GetProperty("rows")[0];
        Assert.Equal("5", row.GetProperty("avg of Quantity").GetString());   // (5 + 7 + 3) / 3
        Assert.Equal("7", row.GetProperty("max of Quantity").GetString());
        Assert.Equal("3", row.GetProperty("min of Quantity").GetString());

        var asc = await box.ExecuteAsync("aggregate", JsonSerializer.Serialize(new
        {
            result_id = "r1", title = "x", group_by = new[] { "Warehouse" }, measures = new object[] { new { op = "sum", column = "Quantity" } }, descending = false, limit = 1,
        }), default);
        using var ascDoc = JsonDocument.Parse(asc);
        Assert.Equal("W2", ascDoc.RootElement.GetProperty("rows")[0].GetProperty("Warehouse").GetString());
        Assert.Single(ascDoc.RootElement.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task Aggregate_WithAnUnknownColumnOrNoMeasure_ReturnsAnError_NotAWrongNumber()
    {
        var (box, _) = await FetchedAsync();

        var badColumn = await box.ExecuteAsync("aggregate", JsonSerializer.Serialize(new
        {
            result_id = "r1", title = "x", group_by = new[] { "NoSuchColumn" }, measures = new object[] { new { op = "count" } },
        }), default);
        var noMeasure = await box.ExecuteAsync("aggregate", JsonSerializer.Serialize(new { result_id = "r1", title = "x", group_by = new[] { "Warehouse" }, measures = Array.Empty<object>() }), default);
        var sumWithoutColumn = await box.ExecuteAsync("aggregate", JsonSerializer.Serialize(new
        {
            result_id = "r1", title = "x", group_by = new[] { "Warehouse" }, measures = new object[] { new { op = "sum" } },
        }), default);
        var unknownResult = await box.ExecuteAsync("aggregate", JsonSerializer.Serialize(new { result_id = "r9", title = "x", group_by = new[] { "Warehouse" }, measures = new object[] { new { op = "count" } } }), default);

        Assert.StartsWith("Error", badColumn);
        Assert.StartsWith("Error", noMeasure);
        Assert.StartsWith("Error", sumWithoutColumn);
        Assert.StartsWith("Error", unknownResult);
    }

    [Fact]
    public async Task OperationalReportRows_NowCarryEveryUsedColumn_SoReportsCanGroupByThem()
    {
        var (_, fetched) = await FetchedAsync();

        using var doc = JsonDocument.Parse(fetched);
        var columns = doc.RootElement.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.Contains("Warehouse", columns);
        Assert.Contains("Status", columns);
        Assert.DoesNotContain("Zone", columns);          // empty everywhere, so left out
    }

    // ---- inventory adjustments and cycle count ----

    [Fact]
    public async Task AdjustmentStep_IsOnlyOfferedWithTheAdjustPermission()
    {
        var (without, _, _, _, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Masters.Create);
        var (with, _, _, _, _, _) = BuildFull("u2", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Inventory.Adjust);

        Assert.DoesNotContain("submit_inventory_adjustment", StepTypes(await without.GetToolsAsync(default)));
        Assert.Contains("submit_inventory_adjustment", StepTypes(await with.GetToolsAsync(default)));
    }

    [Fact]
    public async Task Adjustment_AllowsACountOfZero_ButNeverAGuessedQuantityOrReason()
    {
        var (box, _, _, imports, _, _) = BuildFull("u1", new FakeImports(), [1], PermissionKeys.Ai.Imports, PermissionKeys.Inventory.Adjust);

        var refused = await box.ExecuteAsync("preview_plan", PlanOf("""{"type":"submit_inventory_adjustment","location_code":"A-01-01","material_number":40063613}"""), default);
        var zero = await box.ExecuteAsync("preview_plan", PlanOf("""{"type":"submit_inventory_adjustment","location_code":"A-01-01","material_number":40063613,"counted_quantity":0,"reason_code":"MISSING_STOCK"}"""), default);

        Assert.StartsWith("Error", refused);
        // counted_quantity is optional now (a PKM-only correction keeps the quantity); the step itself refuses when neither it nor correct_pkm is given.
        Assert.Contains("reason_code", refused);
        Assert.Contains("NOTHING HAS BEEN SAVED", zero);       // zero boxes counted is a real answer
        Assert.Single(imports.Previews);
    }

    [Fact]
    public async Task CycleCountReports_AreOfferedOnlyToThoseWhoMayViewThem()
    {
        var (counter, _, _) = Build("u1", PermissionKeys.Menu.ViewCycleCount);
        var (other, _, _) = Build("u2", PermissionKeys.Menu.ViewDashboard);

        Assert.Contains("CycleCountBatches", (await counter.GetToolsAsync(default)).Single(t => t.Name == "run_report").Description);
        Assert.DoesNotContain("CycleCountBatches", (await other.GetToolsAsync(default)).Single(t => t.Name == "run_report").Description);
    }
}
