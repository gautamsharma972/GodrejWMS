using System.Text.Json.Nodes;
using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Infrastructure.Services;

namespace GodrejWMS.Infrastructure.Tests;

public class LocalModelTasksTests
{
    private static AiToolSpec Plan(params string[] types) => new("preview_plan", "long description",
        "{\"type\":\"object\",\"properties\":{\"steps\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"type\":{\"type\":\"string\",\"enum\":["
        + string.Join(",", types.Select(t => $"\"{t}\"")) + "]}}}}}}");

    private static (JsonNode Step, string? Error) CheckPlan(string json, string known, bool afterReply = false)
    {
        var (args, error) = LocalModelTasks.Check("preview_plan", JsonNode.Parse(json), known, afterReply);
        return (error is null ? JsonNode.Parse(args)!["steps"]![0]! : new JsonObject(), error);
    }

    [Fact]
    public void Check_DropsEmptyFilters_AndTurnsTextNumbersIntoNumbers()
    {
        var (args, error) = LocalModelTasks.Check("run_report", JsonNode.Parse("""{"report":"CurrentStock","search":"","sku":"40063613","rack":null,"pkm":0,"location":"Z-99-99"}"""), "Where is 40063613?", false);

        Assert.Null(error);
        Assert.Equal("""{"report":"CurrentStock","sku":40063613}""", args);
    }

    [Fact]
    public void Check_WrapsAFlatStep()
    {
        var (step, error) = CheckPlan("""{"type":"create_brand","code":"ZED","description":"Zed Fresh"}""", "Create brand ZED, Zed Fresh");

        Assert.Null(error);
        Assert.Equal("ZED", step["code"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("Nov 2026")]
    [InlineData("NOV|2026")]
    [InlineData("2026-11")]
    [InlineData("202611")]
    public void Check_ReadsAPkmInAnyUsualForm(string pkm)
    {
        var (step, error) = CheckPlan($$"""{"steps":[{"type":"move_stock","material_number":"40063613","pkm":"{{pkm}}","from_location":"A-01-01","to_location":"B-05-02","quantity_boxes":"10","reason_code":"REORG"}]}""",
            "move 10 boxes of 40063613 PKM Nov 2026 from A-01-01 to B-05-02, reorganization\nREORG - Rack reorganization");

        Assert.Null(error);
        Assert.Equal(202611, step["pkm"]!.GetValue<long>());
    }

    [Theory]
    [InlineData("""{"type":"reject_inward","reference":"GRN-1","reason":"Quality issue"}""", "Reject GRN-1", "reason")]
    [InlineData("""{"type":"reject_inward","reference":"GRN-2","reason":"wrong vehicle"}""", "Reject GRN-1, wrong vehicle", "reference")]
    [InlineData("""{"type":"approve_inventory_adjustment","adjustment_id":12}""", "approve adjustment 812", "adjustment_id")]
    [InlineData("""{"type":"create_pullout","lines":"40063613:50"}""", "pullout of 40063613", "lines")]
    public void Check_RefusesARequiredValueNobodyGave(string json, string known, string field)
    {
        var (_, error) = CheckPlan(json, known);

        Assert.StartsWith("Error", error);
        Assert.Contains(field, error);
    }

    [Fact]
    public void Check_DropsInventedOptionalValues_AndAnUnaskedAcknowledgement()
    {
        const string json = """{"type":"update_aop","code":"AOP1","new_code":"AOP1A","description":"Updated entry","is_active":true}""";
        var (step, error) = CheckPlan(json, "Rename AOP code AOP1 to AOP1A");
        Assert.Null(error);
        Assert.Equal(["type", "code", "new_code"], step.AsObject().Select(p => p.Key));

        const string count = """{"type":"schedule_cycle_count","warehouse":"WH1","racks":"A","from":"2026-12-24 09:00","to":"2026-12-24 18:00","acknowledge_warnings":true}""";
        Assert.Null(CheckPlan(count, "cycle count WH1 rack A tomorrow 9 to 6").Step["acknowledge_warnings"]);
        Assert.NotNull(CheckPlan(count, "cycle count WH1 rack A tomorrow 9 to 6", afterReply: true).Step["acknowledge_warnings"]);
    }

    [Theory]
    [InlineData("Reject requested by user")]
    [InlineData("Quality problem")]
    [InlineData("No reason needed")]
    public void Check_DoesNotAcceptAFillerReason(string reason) =>
        Assert.StartsWith("Error", CheckPlan($$"""{"type":"reject_inward","reference":"GRN-1","reason":"{{reason}}"}""", "Please reject GRN-1, no reason is needed").Error);

    [Fact]
    public void UnknownIdentifiers_FindsAMisreadLocation() =>
        Assert.Equal(["B-01-01"], LocalModelTasks.UnknownIdentifiers("40 boxes at A-01-01 and 25 at B-01-01 (GRN-20261220-000004)", "A-01-01 40 B-02-01 25 GRN-20261220-000004"));

    [Fact]
    public void ReportGuide_SaysNoToProductivity_WhenTheUserHasNoAccess()
    {
        var specs = new[] { new AiToolSpec("run_report", "", """{"properties":{"report":{"enum":["PickingDetails"]}}}""") };

        Assert.Contains("not available", LocalModelTasks.ReportGuideFor([new("user", "Who is the fastest picker?")], specs));
    }

    [Fact]
    public void Compact_NamesColumnsOnce_AndSaysTheRowsArePartial()
    {
        var rows = string.Join(",", Enumerable.Range(1, 40).Select(i => $"{{\"Location\":\"A-01-{i:00}\",\"Zone\":\"\",\"Boxes\":\"{i}\"}}"));

        var o = JsonNode.Parse(LocalModelTasks.Compact($"{{\"result_id\":\"r1\",\"total_rows\":40,\"columns\":[\"Location\",\"Zone\",\"Boxes\"],\"rows\":[{rows}]}}"))!;

        Assert.Equal(LocalModelTasks.RowsToLocalModel, o["rows"]!.AsArray().Count);
        Assert.Equal("""["Location","Boxes"]""", o["columns"]!.ToJsonString());
        Assert.Equal("""["A-01-01","1"]""", o["rows"]![0]!.ToJsonString());
        Assert.Contains("only the first", o["note"]!.GetValue<string>());
    }

    [Fact]
    public void Check_TakesAmountsFromTheUserOnly_NotFromFetchedData()
    {
        const string said = "Truck came with 120 boxes of 40063613 PKM Dec 2026, make the inward";
        var step = JsonNode.Parse("""{"type":"create_inward","lines":"40063613:80:DEC|2026"}""");

        Assert.StartsWith("Error", LocalModelTasks.Check("preview_plan", step, said + "\nrows: 80", false, said, said).Error);
    }

    [Theory]
    [InlineData("relocate to free up space", true)]
    [InlineData("move it", false)]
    public void Check_AcceptsAReasonCodeOnlyWhenTheUserSaidSomethingLikeIt(string words, bool ok)
    {
        var said = "10 boxes of 40063613 PKM Nov 2026 from A-01-01 to B-05-02, " + words;
        var step = JsonNode.Parse("""{"type":"move_stock","material_number":40063613,"pkm":202611,"from_location":"A-01-01","to_location":"B-05-02","quantity_boxes":10,"reason_code":"SpaceOptimization"}""");

        Assert.Equal(ok, LocalModelTasks.Check("preview_plan", step, said + "\nSpaceOptimization - Space Optimization", false, said, said).Error is null);
    }

    [Theory]
    [InlineData("cycle count in WH1 rack A tomorrow", false)]
    [InlineData("cycle count in WH1 rack A tomorrow 9 am to 6 pm", true)]
    public void Check_DoesNotAcceptInventedHours(string said, bool ok) =>
        Assert.Equal(ok, CheckPlan("""{"type":"schedule_cycle_count","warehouse":"WH1","racks":"A","from":"2026-12-24 09:00","to":"2026-12-24 18:00"}""", said).Error is null);

    [Fact]
    public void Check_NoticesOneNumberInTwoFields() =>
        Assert.Contains("cannot both be 30", CheckPlan("""{"type":"update_material","material_number":40063613,"pack_size":30,"pallet_capacity_boxes":30}""", "material 40063613: pack size 12, 30 boxes a pallet").Error);

    [Fact]
    public void Check_FillsTheOnlyReferenceAndTheStatedReason_FromTheUsersWords()
    {
        const string said = "Please reject GRN-20261219-000011 because it was uploaded twice";

        var (args, error) = LocalModelTasks.Check("preview_plan", JsonNode.Parse("""{"type":"reject_inward","reference":null,"reason":"Duplicate"}"""), said, false, said, said);

        Assert.Null(error);
        Assert.Contains("GRN-20261219-000011", args);
        Assert.Contains("it was uploaded twice", args);
    }

    [Fact]
    public void Check_NormalisesPkmInLines_AndRestoresAReferencePrefix()
    {
        Assert.Equal("40063613:100:NOV|2026;40063700:50:NOV|2026", CheckPlan("""{"type":"create_inward","lines":"40063613:100:202611;40063700:50:2026-11"}""",
            "40063613 100 boxes and 40063700 50 boxes, Nov 2026").Step["lines"]!.GetValue<string>());
        Assert.Equal("GRN-20261220-000004", CheckPlan("""{"type":"confirm_inward_putaway","reference":"20261220-000004"}""", "confirm GRN-20261220-000004").Step["reference"]!.GetValue<string>());
    }

    [Fact]
    public void Summary_UsesThePortalsOwnCounts()
    {
        const string output = """{"total_rows":530,"totals_of_all_rows":{"Quantity":22078.000},"columns":[],"rows":[]}""";

        Assert.Equal("I found **530** matching rows. Totals - Boxes: **22,078**. The table shows the details.", LocalModelTasks.Summary(output, ""));
        Assert.StartsWith("Kul **530** rows", LocalModelTasks.Summary(output, LocalModelTasks.LanguageHint("40059327 kaha rakha hai")));
    }

    [Fact]
    public void TidySuggestions_KeepsOnlyWhatAUserWouldType() =>
        Assert.Equal("Done.\n[[next]] Show low stock", LocalModelTasks.TidySuggestions("Done. [[next]] | Can I help more? | Show low stock | batch_number"));

    [Theory]
    [InlineData("import this [Attached file: a.xlsx, upload_id=u123]", true)]
    [InlineData("do what the sheet says", false)]
    public void Check_ImportsOnlyAFileThatWasAttached(string said, bool ok) =>
        Assert.Equal(ok, LocalModelTasks.Check("preview_import", JsonNode.Parse("""{"upload_id":"u123","kind":"materials"}"""), said, false, said, said).Error is null);

    [Fact]
    public void UnknownFigures_CatchesTheModelsOwnArithmetic()
    {
        const string data = """{"total_rows":530,"totals_of_all_rows":{"Quantity":22078.000},"rows":[["C-40-06","42.000"]]}""";

        Assert.Equal(["420"], LocalModelTasks.UnknownFigures("A total of **420** boxes.", data));
        Assert.Empty(LocalModelTasks.UnknownFigures("**22,078** boxes in 530 places, 42 each at C-40-06.", data));
    }

    [Theory]
    [InlineData("pending putaways dikhao", false)]
    [InlineData("pending putaways of the last 7 days", true)]
    public void Check_DropsADatePeriodNobodyAskedFor(string question, bool kept) =>
        Assert.Equal(kept, LocalModelTasks.Check("run_report", JsonNode.Parse("""{"report":"X","from_date":"2026-12-16"}"""), question, false, question).Arguments.Contains("from_date"));

    [Fact]
    public void LeftOut_NoticesAForgottenChange()
    {
        var guide = LocalModelTasks.GuideFor([new("user", "add region NE (North East) and in it create the state AS (Assam)")], [Plan("create_region", "create_state")]);

        Assert.Equal(["create_state"], LocalModelTasks.LeftOut(guide, """{"steps":[{"type":"create_region"}]}"""));
    }

    [Fact]
    public void GuideFor_OffersOnlyWhatTheUserMayDo()
    {
        ChatMessage[] ask = [new("user", "Reject GRN-1, reason wrong vehicle")];

        Assert.Contains("reject_inward", LocalModelTasks.GuideFor(ask, [Plan("reject_inward")]));
        Assert.Contains("not allowed", LocalModelTasks.GuideFor(ask, [Plan("create_brand")]));
        Assert.Contains("not allowed", LocalModelTasks.GuideFor(ask, []));
        Assert.Equal("", LocalModelTasks.GuideFor([new("user", "Where is material 40063613?")], [Plan("move_stock")]));
    }

    [Fact]
    public void GuideFor_FollowsAShortAnswerBackToTheRequest()
    {
        ChatMessage[] chat = [new("user", "Reject GRN-1"), new("assistant", "What is the reason?"), new("user", "damaged boxes")];

        Assert.Contains("reject_inward", LocalModelTasks.GuideFor(chat, [Plan("reject_inward")]));
    }

    [Theory]
    [InlineData("<tool_call>\n{\"name\": \"my_warehouses\", \"arguments\": {}}\n</tool_call>", "run_report", "MyWarehouses")]
    [InlineData("<tool_call>\n{\"name\": \"run_report\", \"arguments\": {\"report\": \"MyWarehouses\"}}", "run_report", "MyWarehouses")]
    [InlineData("<tool_call>\n{\"name\": \"create_brand\", \"arguments\": {\"code\": \"ZED\"}}\n</tool_call>", "preview_plan", "create_brand")]
    [InlineData("Here it is: {\"steps\":[{\"type\":\"create_brand\",\"code\":\"ZED\"}]}", "preview_plan", "create_brand")]
    public void ReadCalls_UnderstandsNearMisses(string reply, string tool, string contains)
    {
        var report = new AiToolSpec("run_report", "", """{"properties":{"report":{"enum":["MyWarehouses","CurrentStock"]}}}""");

        var (_, calls) = LocalModelTasks.ReadCalls(reply, [report, Plan("create_brand")]);

        var call = Assert.Single(calls);
        Assert.Equal(tool, call.Name);
        Assert.Contains(contains, call.Arguments.ToJsonString());
    }

    [Fact]
    public void ReadCalls_LeavesAnOrdinaryAnswerAlone()
    {
        var (text, calls) = LocalModelTasks.ReadCalls("There are 40 boxes at A-01-01.", [Plan("create_brand")]);

        Assert.Empty(calls);
        Assert.Equal("There are 40 boxes at A-01-01.", text);
    }

    [Fact]
    public void EveryPlanStep_HasAGuide()
    {
        var specs = new[] { Plan([.. AiPlanSteps.All.Select(d => d.Type)]) };
        var covered = LocalModelTasks.CoveredSteps;

        Assert.Empty(AiPlanSteps.All.Select(d => d.Type).Except(covered));
        Assert.Empty(covered.Except(AiPlanSteps.All.Select(d => d.Type)));
        Assert.DoesNotContain("long description", LocalModelTasks.Simplify(specs)[0].Description);
    }
}
