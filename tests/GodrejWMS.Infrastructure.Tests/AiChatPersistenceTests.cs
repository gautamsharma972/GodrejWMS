using GodrejWMS.Application.Features.Reports.Chat;
using GodrejWMS.Web.Components.Shared;
using Xunit;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>The chat is saved in the browser tab and comes back after a refresh.</summary>
public class AiChatPersistenceTests
{
    [Fact]
    public void ChatSurvivesSaveAndRestore_IncludingTablesChartsAndCardState()
    {
        var before = new AiChatSession { WidgetOpen = true };
        before.Turns.Add(new AiChatTurn("user", "stock by warehouse", []));
        before.Turns.Add(new AiChatTurn("assistant", "Here you go", [new ChatAttachment("table", "Stock", ["A", "B"], [["1", "2"]], 1), new ChatAttachment("bar", "Chart", Points: [new ChatPoint("x", 3m)])], false, ["next?"]));
        before.ActionState["a1"] = "done";

        var after = new AiChatSession();
        after.Restore(before.Serialize());

        Assert.True(after.Restored);
        Assert.True(after.WidgetOpen);
        Assert.Equal(2, after.Turns.Count);
        Assert.Equal("table", after.Turns[1].Attachments[0].Type);
        Assert.Equal("1", after.Turns[1].Attachments[0].Rows![0][0]);
        Assert.Equal(3m, after.Turns[1].Attachments[1].Points![0].Value);
        Assert.Equal(["next?"], after.Turns[1].Suggestions);
        Assert.Equal("done", after.ActionState["a1"]);
    }

    [Fact]
    public void Restore_PutsTheSavedChatInFrontOfAMessageAlreadyAskedThisPageLoad()
    {
        var saved = new AiChatSession();
        saved.Turns.Add(new AiChatTurn("user", "old question", []));

        var now = new AiChatSession();
        now.Turns.Add(new AiChatTurn("user", "new question", []));
        now.Restore(saved.Serialize());

        Assert.Equal(["old question", "new question"], now.Turns.Select(t => t.Text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json {")]
    public void BadOrMissingSavedData_IsIgnored(string? json)
    {
        var session = new AiChatSession();
        session.Restore(json);

        Assert.True(session.Restored);
        Assert.Empty(session.Turns);
    }

    [Fact]
    public void ALongChat_IsTrimmedFromTheOldestEnd_SoItStillFitsTheBrowserLimit()
    {
        var big = new AiChatSession();
        var chunk = new string('x', 100_000);
        for (var i = 0; i < 40; i++) big.Turns.Add(new AiChatTurn(i % 2 == 0 ? "user" : "assistant", $"{i}:{chunk}", []));

        var json = big.Serialize();
        var restored = new AiChatSession();
        restored.Restore(json);

        Assert.True(json.Length <= 1_500_000);
        Assert.StartsWith("39:", restored.Turns[^1].Text);
    }
}
