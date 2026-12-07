using GodrejWMS.Application.Features.Reports.Chat;
using Xunit;

namespace GodrejWMS.Application.Tests;

public class ChatMarkdownTests
{
    [Fact]
    public void ModelOutput_IsEncodedFirst_SoItCanNeverInjectMarkup()
    {
        var html = ChatMarkdown.Render("<script>alert(1)</script> **<img src=x onerror=alert(1)>** [a](javascript:alert(1))");

        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("<strong>&lt;img", html);   // decoration is applied to ENCODED text only
    }

    [Fact]
    public void Paragraphs_Bold_AndCode_Render()
    {
        Assert.Equal("<p>Total is <strong>2,18,784</strong> boxes (<code>CurrentStock</code>).</p>",
            ChatMarkdown.Render("Total is **2,18,784** boxes (`CurrentStock`)."));
    }

    [Fact]
    public void BulletLists_AndNestedLists_Render()
    {
        var html = ChatMarkdown.Render("Putaways\n- GRN-1 has 1 line\n- GRN-2 has 2 lines:\n  - 40041526: 480 boxes\n  - 40066504: 1,128 boxes\n- done");

        Assert.Equal("<p>Putaways</p><ul><li>GRN-1 has 1 line</li><li>GRN-2 has 2 lines:</li><ul><li>40041526: 480 boxes</li><li>40066504: 1,128 boxes</li></ul><li>done</li></ul>", html);
    }

    [Fact]
    public void NumberedLists_Headings_AndBlankLines_Render()
    {
        var html = ChatMarkdown.Render("## Next steps\n1. Check the file\n2. Press Confirm\n\nThat is all.");

        Assert.Equal("<div class=\"md-h\">Next steps</div><ol><li>Check the file</li><li>Press Confirm</li></ol><p>That is all.</p>", html);
    }

    [Fact]
    public void Tables_Render_WithoutTheSeparatorRow()
    {
        var html = ChatMarkdown.Render("| Warehouse | Boxes |\n|---|---|\n| W1 | 120 |\n| W2 | 80 |");

        Assert.Contains("<th>Warehouse</th><th>Boxes</th>", html);
        Assert.Contains("<td>W1</td><td>120</td>", html);
        Assert.DoesNotContain("---", html);
    }

    [Fact]
    public void Empty_ReturnsEmpty() => Assert.Equal("", ChatMarkdown.Render("  "));
}
