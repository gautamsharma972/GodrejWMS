using GodrejWMS.Infrastructure.Services;

namespace GodrejWMS.Infrastructure.Tests;

/// <summary>The app asks for permission exactly when this names a company, so it must match where chat data really goes.</summary>
public class AiOutsideCompanyTests
{
    [Theory]
    [InlineData("Claude", "Anthropic")]
    [InlineData("claude", "Anthropic")]
    [InlineData("OpenAI", "OpenAI")]
    [InlineData("Ollama", null)]
    [InlineData("", null)]
    public void OutsideCompany_IsNamed_OnlyWhenDataLeavesOurServers(string provider, string? company) =>
        Assert.Equal(company, new AiOptions { Provider = provider }.OutsideCompany);
}
