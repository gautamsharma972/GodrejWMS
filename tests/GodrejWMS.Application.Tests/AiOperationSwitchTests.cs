using GodrejWMS.Application.Features.Reports.Chat;
using Xunit;

namespace GodrejWMS.Application.Tests;

public class AiOperationSwitchTests
{
    [Fact]
    public void EveryPlanStepOfAChangeKind_BelongsToASwitch_AndOnlyReportStepsAreAlwaysOn()
    {
        var always = AiPlanSteps.All.Where(s => AiOperations.OfStep(s.Type) is null).Select(s => s.Type).OrderBy(t => t).ToList();

        // These stay available whatever is switched off: they only schedule the user's own reports or set a picker's brands.
        Assert.Equal(["cancel_scheduled_report", "schedule_report", "set_picker_brands"], always);
        Assert.All(AiPlanSteps.All, s => { if (AiOperations.OfStep(s.Type) is { } op) Assert.True(AiOperations.IsKnown(op)); });
    }

    [Theory]
    [InlineData("submit_inventory_adjustment", "inventory")]
    [InlineData("add_stock_record", "inventory")]
    [InlineData("schedule_cycle_count", "cycle_count")]
    [InlineData("close_cycle_count", "cycle_count")]
    [InlineData("create_inward", "inward")]
    [InlineData("confirm_inward_putaway", "inward")]
    [InlineData("create_pullout", "outward")]
    [InlineData("confirm_pullout", "outward")]
    [InlineData("create_material", "materials")]
    [InlineData("update_material", "materials")]
    [InlineData("create_brand", "masters")]
    [InlineData("create_plant", "masters")]
    [InlineData("update_season", "masters")]
    public void StepsAreGroupedUnderTheRightSwitch(string step, string expected) => Assert.Equal(expected, AiOperations.OfStep(step));

    [Fact]
    public void UploadsFollowTheirSwitch()
    {
        Assert.Equal("inward", AiOperations.OfImport(AiImportKind.InwardPkm));
        Assert.Equal("inward", AiOperations.OfImport(AiImportKind.InwardNoPkm));
        Assert.Equal("outward", AiOperations.OfImport(AiImportKind.Pullout));
        Assert.Equal("materials", AiOperations.OfImport(AiImportKind.Materials));
    }

    [Fact]
    public void StoredValue_IgnoresUnknownKeys_AndDuplicates() =>
        Assert.Equal(["inventory", "inward"], AiOperations.Parse(" inventory, bogus ,inward,inventory"));
}

public class AiRoleLimitTests
{
    private static Dictionary<string, int> Map(string stored) => AiRoleLimits.Parse(stored);

    [Fact]
    public void ARoleWithNoLimitSet_GetsTheDefaultOfFivePerHour() =>
        Assert.Equal(5, AiRoleLimits.For(["Pickers"], Map("")));

    [Fact]
    public void ALimitSetByThePlatformAdmin_ReplacesTheDefault_AndZeroMeansNoLimit()
    {
        var map = Map("Supervisor=30;Superadmin=0");

        Assert.Equal(30, AiRoleLimits.For(["Supervisor"], map));
        Assert.Null(AiRoleLimits.For(["Superadmin"], map));
        Assert.Equal(5, AiRoleLimits.For(["Pickers"], map));
    }

    [Fact]
    public void SeveralRoles_UseTheMostGenerousLimit()
    {
        var map = Map("Supervisor=30");

        Assert.Equal(30, AiRoleLimits.For(["Pickers", "Supervisor"], map));
        Assert.Null(AiRoleLimits.For(["Pickers", "Superadmin"], Map("Superadmin=0")));
    }

    [Fact]
    public void StoredValue_RoundTrips_AndDropsJunk()
    {
        var text = AiRoleLimits.Serialize(new Dictionary<string, int> { ["Pickers"] = 8, ["Bad;Role"] = 3, ["Too Many"] = 999999, ["Admin"] = 0 });

        Assert.Equal("Admin=0;Pickers=8", text);
        Assert.Equal(8, AiRoleLimits.Parse(text)["pickers"]);
    }
}
