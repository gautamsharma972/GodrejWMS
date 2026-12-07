using GodrejWMS.Application.Features.Reports.Chat;
using Xunit;

namespace GodrejWMS.Application.Tests;

public class ChatSuggestionsTests
{
    [Fact]
    public void TheMarkerLine_IsRemovedFromTheText_AndBecomesSuggestions()
    {
        var (text, next) = ChatSuggestions.Split("There are **120** boxes.\n[[next]] Show as a pie chart | Export to Excel | Which warehouse is fullest?");

        Assert.Equal("There are **120** boxes.", text);
        Assert.Equal(["Show as a pie chart", "Export to Excel", "Which warehouse is fullest?"], next);
    }

    [Fact]
    public void TextWithoutAMarker_IsUnchanged()
    {
        var (text, next) = ChatSuggestions.Split("Just an answer.");

        Assert.Equal("Just an answer.", text);
        Assert.Empty(next);
    }

    [Fact]
    public void Suggestions_AreCapped_DeduplicatedAndTrimmed()
    {
        var (_, next) = ChatSuggestions.Split("ok\n[[next]] one q | One Q | \"two q\" | three q | four q | x");

        Assert.Equal(["one q", "two q", "three q"], next);   // duplicate dropped, quotes trimmed, too-short dropped, max 3
    }

    [Fact]
    public void AMarkerInTheMiddleOfAnswer_IsStillRemoved()
    {
        var (text, next) = ChatSuggestions.Split("first\n[[next]] a b c\nsecond");

        Assert.Equal("first\nsecond", text);
        Assert.Equal(["a b c"], next);
    }
}
