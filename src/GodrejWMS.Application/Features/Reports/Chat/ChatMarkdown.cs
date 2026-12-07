using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GodrejWMS.Application.Features.Reports.Chat;

/// <summary>Turns the assistant's light markdown (paragraphs, #headings, - and 1. lists with nesting, | tables |, **bold**, *italic*, `code`) into
/// safe HTML. Every character of the model's text is HTML-encoded FIRST and only then decorated, so model output can never inject markup.</summary>
public static partial class ChatMarkdown
{
    public static string Render(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var lines = text.Replace("\r", "").Split('\n');
        var sb = new StringBuilder();
        var lists = new Stack<(string Tag, int Level)>();
        var inParagraph = false;

        void CloseLists(int toLevel = -1)
        {
            while (lists.Count > 0 && lists.Peek().Level > toLevel) sb.Append("</").Append(lists.Pop().Tag).Append('>');
        }

        void CloseParagraph()
        {
            if (inParagraph) { sb.Append("</p>"); inParagraph = false; }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) { CloseParagraph(); CloseLists(); continue; }

            // table: consecutive lines starting with |
            if (line.TrimStart().StartsWith('|'))
            {
                CloseParagraph(); CloseLists();
                var rows = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('|')) rows.Add(lines[i++].Trim());
                i--;
                AppendTable(sb, rows);
                continue;
            }

            var heading = HeadingRegex().Match(line);
            if (heading.Success)
            {
                CloseParagraph(); CloseLists();
                sb.Append("<div class=\"md-h\">").Append(Inline(heading.Groups[2].Value)).Append("</div>");
                continue;
            }

            var item = ListRegex().Match(line);
            if (item.Success)
            {
                CloseParagraph();
                var level = item.Groups[1].Length / 2;
                var tag = char.IsDigit(item.Groups[2].Value[0]) ? "ol" : "ul";
                CloseLists(level);
                if (lists.Count == 0 || lists.Peek().Level < level || lists.Peek().Tag != tag)
                {
                    if (lists.Count > 0 && lists.Peek().Level == level) sb.Append("</").Append(lists.Pop().Tag).Append('>');
                    sb.Append('<').Append(tag).Append('>');
                    lists.Push((tag, level));
                }

                sb.Append("<li>").Append(Inline(item.Groups[3].Value)).Append("</li>");
                continue;
            }

            CloseLists();
            if (!inParagraph) { sb.Append("<p>"); inParagraph = true; } else sb.Append("<br>");
            sb.Append(Inline(line.Trim()));
        }

        CloseParagraph(); CloseLists();
        return sb.ToString();
    }

    private static void AppendTable(StringBuilder sb, List<string> rows)
    {
        static List<string> Cells(string row) => [.. row.Trim('|').Split('|').Select(c => c.Trim())];
        var body = rows.Where(r => !SeparatorRegex().IsMatch(r)).ToList();
        if (body.Count == 0) return;
        sb.Append("<div class=\"md-table\"><table><thead><tr>");
        foreach (var c in Cells(body[0])) sb.Append("<th>").Append(Inline(c)).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var row in body.Skip(1))
        {
            sb.Append("<tr>");
            foreach (var c in Cells(row)) sb.Append("<td>").Append(Inline(c)).Append("</td>");
            sb.Append("</tr>");
        }

        sb.Append("</tbody></table></div>");
    }

    private static string Inline(string s)
    {
        var e = WebUtility.HtmlEncode(s);
        e = CodeRegex().Replace(e, "<code>$1</code>");
        e = BoldRegex().Replace(e, "<strong>$1</strong>");
        e = ItalicRegex().Replace(e, "<em>$1</em>");
        return e;
    }

    [GeneratedRegex(@"^(#{1,4})\s+(.*)$")] private static partial Regex HeadingRegex();
    [GeneratedRegex(@"^(\s*)([-*\u2022]|\d+[.)])\s+(.*)$")] private static partial Regex ListRegex();
    [GeneratedRegex(@"^\|?[\s:\-|]+\|?$")] private static partial Regex SeparatorRegex();
    [GeneratedRegex(@"`([^`]+)`")] private static partial Regex CodeRegex();
    [GeneratedRegex(@"\*\*(.+?)\*\*")] private static partial Regex BoldRegex();
    [GeneratedRegex(@"(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])")] private static partial Regex ItalicRegex();
}
