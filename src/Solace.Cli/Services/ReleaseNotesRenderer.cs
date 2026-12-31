using System.Globalization;
using System.Text;
using Solace.Cli.Models;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Solace.Cli.Services;

internal static class ReleaseNotesRenderer
{
    public static void RenderNotices(IAnsiConsole console, IReadOnlyList<VersionedReleaseNotices> notices)
    {
        var breakingEntries = notices.Where(notice => notice.Notices.HasBreakingChanges).ToList();
        var upgradeEntries = notices.Where(notice => notice.Notices.HasUpgradeNotes).ToList();

        if (breakingEntries.Count > 0)
        {
            var rows = BuildNoticeRows(
                [.. breakingEntries.Select(entry => (entry.TagName, entry.Notices.BreakingChanges!))],
                tagColor: "bold red",
                showVersionHeaders: breakingEntries.Count > 1 || notices.Count > 1);

            console.WriteLine();
            console.Write(new Panel(new Rows(rows))
            {
                Header = new PanelHeader("[bold red] Breaking Changes [/]"),
                Border = BoxBorder.Rounded,
                BorderStyle = new Style(Color.Red),
                Padding = new Padding(1, 0),
                Expand = true,
            });
        }

        if (upgradeEntries.Count > 0)
        {
            var rows = BuildNoticeRows(
                [.. upgradeEntries.Select(entry => (entry.TagName, entry.Notices.UpgradeNotes!))],
                tagColor: "bold yellow",
                showVersionHeaders: upgradeEntries.Count > 1 || notices.Count > 1);

            console.WriteLine();
            console.Write(new Panel(new Rows(rows))
            {
                Header = new PanelHeader("[bold yellow] Upgrade Notes [/]"),
                Border = BoxBorder.Rounded,
                BorderStyle = new Style(Color.Yellow),
                Padding = new Padding(1, 0),
                Expand = true,
            });
        }
    }

    public static void RenderFullReleaseNotes(IAnsiConsole console, IReadOnlyList<GitHubRelease> releases)
    {
        for (var i = 0; i < releases.Count; i++)
        {
            var release = releases[i];
            if (i > 0)
            {
                console.WriteLine();
            }

            var headerBuilder = new StringBuilder();
            headerBuilder.Append(CultureInfo.InvariantCulture, $"[bold cyan]{Markup.Escape(release.TagName)}[/]");

            if (!string.IsNullOrWhiteSpace(release.Name) &&
                !string.Equals(release.Name.Trim(), release.TagName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                headerBuilder.Append(CultureInfo.InvariantCulture, $" [white]- {Markup.Escape(release.Name.Trim())}[/]");
            }

            if (release.Prerelease)
            {
                headerBuilder.Append(" [yellow](pre-release)[/]");
            }

            if (release.PublishedAt is { } publishedAt)
            {
                headerBuilder.Append(CultureInfo.InvariantCulture, $" [grey]({publishedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})[/]");
            }

            console.Write(new Rule(headerBuilder.ToString())
            {
                Justification = Justify.Left,
                Style = new Style(Color.Cyan),
            });

            if (string.IsNullOrWhiteSpace(release.Body))
            {
                console.MarkupLine("[grey]No release notes provided.[/]");
            }
            else
            {
                var renderables = RenderMarkdownToRenderables(release.Body);
                if (renderables.Count > 0)
                {
                    console.Write(new Rows(renderables));
                }
            }

            if (!string.IsNullOrWhiteSpace(release.HtmlUrl))
            {
                console.WriteLine();
                var escapedUrl = Markup.Escape(release.HtmlUrl);
                var linkMarkup = IsSafeSpectreLinkUrl(release.HtmlUrl)
                    ? $"[cyan underline link={release.HtmlUrl}]{escapedUrl}[/]"
                    : $"[cyan underline]{escapedUrl}[/]";
                console.MarkupLine($"[grey]GitHub Release:[/] {linkMarkup}");
            }
        }
    }

    internal static List<IRenderable> RenderMarkdownToRenderables(string markdown)
    {
        var result = new List<IRenderable>();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return result;
        }

        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var inCodeFence = false;
        var fenceChar = '\0';
        var fenceLength = 0;
        var lastWasBlank = true;

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var rawLine = lines[lineIndex];
            if (ReleaseNotesParser.TryMatchFence(rawLine, out var matchedChar, out var matchedLen))
            {
                if (!inCodeFence)
                {
                    inCodeFence = true;
                    fenceChar = matchedChar;
                    fenceLength = matchedLen;
                }
                else if (matchedChar == fenceChar && matchedLen >= fenceLength && rawLine.Trim().Trim(matchedChar).Length is 0)
                {
                    inCodeFence = false;
                }
                else
                {
                    result.Add(new Markup($"[grey]  {Markup.Escape(rawLine)}[/]"));
                    lastWasBlank = false;
                }

                continue;
            }

            if (inCodeFence)
            {
                result.Add(new Markup($"[grey]  {Markup.Escape(rawLine)}[/]"));
                lastWasBlank = false;
                continue;
            }

            var trimmed = rawLine.Trim();
            if (trimmed.Length is 0)
            {
                if (!lastWasBlank)
                {
                    result.Add(Text.Empty);
                    lastWasBlank = true;
                }

                continue;
            }

            lastWasBlank = false;

            if (IsHorizontalRule(trimmed))
            {
                result.Add(new Rule { Style = new Style(Color.Grey) });
                continue;
            }

            if (ReleaseNotesParser.TryParseHeading(rawLine, out var level, out var headingText))
            {
                var style = level switch
                {
                    1 => "bold underline cyan",
                    2 => "bold yellow",
                    _ => "bold white",
                };
                result.Add(new Markup($"[{style}]{FormatInlineMarkdown(headingText)}[/]"));
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                var quoteText = trimmed[1..].TrimStart();
                if (TryParseGitHubAlert(quoteText, out var alertTitle, out var alertHeaderStyle, out var alertColor))
                {
                    var alertLines = new List<string>();
                    while (lineIndex + 1 < lines.Length && lines[lineIndex + 1].TrimStart().StartsWith('>'))
                    {
                        lineIndex++;
                        alertLines.Add(StripQuotePrefix(lines[lineIndex]));
                    }

                    var innerRenderables = alertLines.Count > 0
                        ? RenderMarkdownToRenderables(string.Join('\n', alertLines))
                        : [];

                    if (innerRenderables.Count > 0)
                    {
                        result.Add(new Panel(new Rows(innerRenderables))
                        {
                            Header = new PanelHeader($"[{alertHeaderStyle}] {alertTitle} [/]"),
                            Border = BoxBorder.Rounded,
                            BorderStyle = new Style(alertColor),
                            Padding = new Padding(1, 0),
                            Expand = true,
                        });
                    }
                    else
                    {
                        result.Add(new Markup($"[{alertHeaderStyle}]│ {alertTitle}[/]"));
                    }

                    continue;
                }

                result.Add(new Markup($"[grey]│[/] {FormatInlineMarkdown(quoteText)}"));
                continue;
            }

            if (TryParseTable(lines, ref lineIndex, out var table))
            {
                result.Add(table);
                continue;
            }

            if (TryParseUnorderedListItem(rawLine, out var indentSpaces, out var itemText))
            {
                var indent = new string(' ', int.Min(indentSpaces, 8));
                if (TryParseTaskListItem(itemText, out var isChecked, out var taskText))
                {
                    var checkbox = isChecked ? "[green]☑[/]" : "[grey]☐[/]";
                    result.Add(new Markup($"{indent}{checkbox} {FormatInlineMarkdown(taskText)}"));
                }
                else
                {
                    result.Add(new Markup($"{indent}[cyan]•[/] {FormatInlineMarkdown(itemText)}"));
                }

                continue;
            }

            if (TryParseOrderedListItem(rawLine, out var ordIndent, out var numberPrefix, out var ordText))
            {
                var indent = new string(' ', int.Min(ordIndent, 8));
                result.Add(new Markup($"{indent}[cyan]{Markup.Escape(numberPrefix)}[/] {FormatInlineMarkdown(ordText)}"));
                continue;
            }

            result.Add(new Markup(FormatInlineMarkdown(rawLine.TrimEnd())));
        }

        while (result.Count > 0 && ReferenceEquals(result[^1], Text.Empty))
        {
            result.RemoveAt(result.Count - 1);
        }

        return result;
    }

    internal static string FormatInlineMarkdown(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length + 16);
        var i = 0;

        while (i < text.Length)
        {
            // Escape for ASCII punctuation
            if (text[i] is '\\' && i + 1 < text.Length && IsAsciiPunctuation(text[i + 1]))
            {
                AppendEscapedChar(builder, text[i + 1]);
                i += 2;
                continue;
            }

            // Inline code: `...`
            if (text[i] is '`')
            {
                var closeIndex = text.IndexOf('`', i + 1);
                if (closeIndex > i + 1)
                {
                    var code = text.Substring(i + 1, closeIndex - i - 1);
                    builder.Append("[cyan]");
                    builder.Append(Markup.Escape(code));
                    builder.Append("[/]");
                    i = closeIndex + 1;
                    continue;
                }
            }

            // Markdown link: [label](url)
            if (text[i] is '[')
            {
                var closeBracket = FindUnescaped(text, "]", i + 1);
                if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] is '(')
                {
                    var closeParen = FindUnescaped(text, ")", closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        var label = text.Substring(i + 1, closeBracket - i - 1);
                        var url = text.Substring(closeBracket + 2, closeParen - closeBracket - 2).Trim();
                        if (IsSafeSpectreLinkUrl(url))
                        {
                            builder.Append("[cyan underline link=");
                            builder.Append(url);
                            builder.Append(']');
                            builder.Append(Markup.Escape(UnescapeAsciiPunctuation(label)));
                            builder.Append("[/]");
                            i = closeParen + 1;
                            continue;
                        }
                    }
                }
            }

            // Bare URL: https://... or http://...
            if (TryMatchBareUrl(text, i, out var bareUrl, out var bareUrlLabel, out var bareUrlEnd))
            {
                builder.Append("[cyan underline link=");
                builder.Append(bareUrl);
                builder.Append(']');
                builder.Append(Markup.Escape(bareUrlLabel));
                builder.Append("[/]");
                i = bareUrlEnd;
                continue;
            }

            // GitHub mention: @username
            if (TryMatchGitHubMention(text, i, out var username, out var mentionEnd))
            {
                builder.Append("[cyan underline link=https://github.com/");
                builder.Append(username);
                builder.Append("]@");
                builder.Append(username);
                builder.Append("[/]");
                i = mentionEnd;
                continue;
            }

            // GitHub issue/PR shorthand: #123
            if (TryMatchIssueReference(text, i, out var issueNumber, out var issueEnd))
            {
                builder.Append("[cyan underline link=https://github.com/");
                builder.Append(UpdateService.GitHubRepo);
                builder.Append("/issues/");
                builder.Append(issueNumber);
                builder.Append("]#");
                builder.Append(issueNumber);
                builder.Append("[/]");
                i = issueEnd;
                continue;
            }

            // Bold italic: ***...***
            if (i + 2 < text.Length && text[i] is '*' && text[i + 1] is '*' && text[i + 2] is '*')
            {
                var closeIndex = FindUnescaped(text, "***", i + 3);
                if (closeIndex > i + 3)
                {
                    var inner = text.Substring(i + 3, closeIndex - i - 3);
                    builder.Append("[bold italic]");
                    builder.Append(FormatInlineMarkdown(inner));
                    builder.Append("[/]");
                    i = closeIndex + 3;
                    continue;
                }
            }

            // Bold italic: ___...___
            if (i + 2 < text.Length && text[i] is '_' && text[i + 1] is '_' && text[i + 2] is '_' && IsUnderscoreOpenBoundary(text, i))
            {
                var closeIndex = FindUnescapedWithCloseBoundary(text, "___", i + 3);
                if (closeIndex > i + 3)
                {
                    var inner = text.Substring(i + 3, closeIndex - i - 3);
                    builder.Append("[bold italic]");
                    builder.Append(FormatInlineMarkdown(inner));
                    builder.Append("[/]");
                    i = closeIndex + 3;
                    continue;
                }
            }

            // Bold: **...**
            if (i + 1 < text.Length && text[i] is '*' && text[i + 1] is '*')
            {
                var closeIndex = FindUnescaped(text, "**", i + 2);
                if (closeIndex > i + 2)
                {
                    var inner = text.Substring(i + 2, closeIndex - i - 2);
                    builder.Append("[bold]");
                    builder.Append(FormatInlineMarkdown(inner));
                    builder.Append("[/]");
                    i = closeIndex + 2;
                    continue;
                }
            }

            // Bold: __...__
            if (i + 1 < text.Length && text[i] is '_' && text[i + 1] is '_' && IsUnderscoreOpenBoundary(text, i))
            {
                var closeIndex = FindUnescapedWithCloseBoundary(text, "__", i + 2);
                if (closeIndex > i + 2)
                {
                    var inner = text.Substring(i + 2, closeIndex - i - 2);
                    builder.Append("[bold]");
                    builder.Append(FormatInlineMarkdown(inner));
                    builder.Append("[/]");
                    i = closeIndex + 2;
                    continue;
                }
            }

            // Strikethrough: ~~...~~
            if (i + 1 < text.Length && text[i] is '~' && text[i + 1] is '~')
            {
                var closeIndex = FindUnescaped(text, "~~", i + 2);
                if (closeIndex > i + 2)
                {
                    var inner = text.Substring(i + 2, closeIndex - i - 2);
                    builder.Append("[strikethrough]");
                    builder.Append(FormatInlineMarkdown(inner));
                    builder.Append("[/]");
                    i = closeIndex + 2;
                    continue;
                }
            }

            // Italic: *...*
            if (text[i] is '*' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text[i + 1] is not '*')
            {
                var closeIndex = FindUnescaped(text, "*", i + 1);
                if (closeIndex > i + 1 && !char.IsWhiteSpace(text[closeIndex - 1]))
                {
                    var inner = text.Substring(i + 1, closeIndex - i - 1);
                    builder.Append("[italic]");
                    builder.Append(FormatInlineMarkdown(inner));
                    builder.Append("[/]");
                    i = closeIndex + 1;
                    continue;
                }
            }

            // Italic: _..._
            if (text[i] is '_' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text[i + 1] is not '_' && IsUnderscoreOpenBoundary(text, i))
            {
                var closeIndex = FindUnescapedWithCloseBoundary(text, "_", i + 1);
                if (closeIndex > i + 1 && !char.IsWhiteSpace(text[closeIndex - 1]))
                {
                    var inner = text.Substring(i + 1, closeIndex - i - 1);
                    builder.Append("[italic]");
                    builder.Append(FormatInlineMarkdown(inner));
                    builder.Append("[/]");
                    i = closeIndex + 1;
                    continue;
                }
            }

            // Escape Spectre brackets
            AppendEscapedChar(builder, text[i]);
            i++;
        }

        return builder.ToString();
    }

    private static List<IRenderable> BuildNoticeRows(
        List<(string TagName, string Markdown)> entries,
        string tagColor,
        bool showVersionHeaders)
    {
        var rows = new List<IRenderable>();
        for (var i = 0; i < entries.Count; i++)
        {
            var (tagName, markdown) = entries[i];
            if (i > 0)
            {
                rows.Add(Text.Empty);
            }

            if (showVersionHeaders)
            {
                rows.Add(new Markup($"[{tagColor}]{Markup.Escape(tagName)}[/]"));
            }

            rows.AddRange(RenderMarkdownToRenderables(markdown));
        }

        return rows;
    }

    private static bool TryParseGitHubAlert(string quoteText, out string title, out string headerStyle, out Color borderColor)
    {
        switch (quoteText.Trim().ToUpperInvariant())
        {
            case "[!NOTE]":
                title = "Note";
                headerStyle = "bold blue";
                borderColor = Color.Blue;
                return true;
            case "[!TIP]":
                title = "Tip";
                headerStyle = "bold green";
                borderColor = Color.Green;
                return true;
            case "[!IMPORTANT]":
                title = "Important";
                headerStyle = "bold purple";
                borderColor = Color.Purple;
                return true;
            case "[!WARNING]":
                title = "Warning";
                headerStyle = "bold yellow";
                borderColor = Color.Yellow;
                return true;
            case "[!CAUTION]":
                title = "Caution";
                headerStyle = "bold red";
                borderColor = Color.Red;
                return true;
            default:
                title = string.Empty;
                headerStyle = string.Empty;
                borderColor = Color.Default;
                return false;
        }
    }

    private static string StripQuotePrefix(string line)
    {
        var trimmedStart = line.TrimStart();
        if (trimmedStart.Length is 0 || trimmedStart[0] is not '>')
        {
            return line;
        }

        var rest = trimmedStart[1..];
        return rest.Length > 0 && rest[0] is ' ' ? rest[1..] : rest;
    }

    private static bool TryMatchGitHubMention(string text, int startIndex, out string username, out int endIndex)
    {
        username = string.Empty;
        endIndex = startIndex;

        if (text[startIndex] is not '@')
        {
            return false;
        }

        // Avoid matching email addresses (e.g. user@example.com)
        if (startIndex > 0 && (char.IsAsciiLetterOrDigit(text[startIndex - 1]) || text[startIndex - 1] is '_' or '-' or '.'))
        {
            return false;
        }

        var pos = startIndex + 1;
        if (pos >= text.Length || !char.IsAsciiLetterOrDigit(text[pos]))
        {
            return false;
        }

        var maxEnd = int.Min(text.Length, pos + 39);
        while (pos < maxEnd && (char.IsAsciiLetterOrDigit(text[pos]) || text[pos] is '-'))
        {
            pos++;
        }

        // GitHub usernames cannot end with a hyphen
        while (pos > startIndex + 1 && text[pos - 1] is '-')
        {
            pos--;
        }

        if (pos <= startIndex + 1)
        {
            return false;
        }

        username = text[(startIndex + 1)..pos];
        endIndex = pos;
        return true;
    }

    private static bool TryMatchBareUrl(string text, int startIndex, out string url, out string label, out int endIndex)
    {
        url = string.Empty;
        label = string.Empty;
        endIndex = startIndex;

        var slice = text.AsSpan(startIndex);
        if (!slice.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !slice.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (startIndex > 0 && !char.IsWhiteSpace(text[startIndex - 1]) && text[startIndex - 1] is not ('(' or '<'))
        {
            return false;
        }

        var pos = startIndex;
        while (pos < text.Length && !char.IsWhiteSpace(text[pos]) && text[pos] is not ('<' or '>' or '"' or '\'' or '[' or ']'))
        {
            pos++;
        }

        // Trim trailing sentence punctuation
        while (pos > startIndex && text[pos - 1] is '.' or ',' or ';' or ':' or '!' or '?' or ')')
        {
            if (text[pos - 1] is ')' && text.AsSpan(startIndex, pos - startIndex).Count('(') >= text.AsSpan(startIndex, pos - startIndex).Count(')'))
            {
                break;
            }

            pos--;
        }

        var candidate = text[startIndex..pos];
        if (!IsSafeSpectreLinkUrl(candidate))
        {
            return false;
        }

        url = candidate;
        label = TryShortenRepoIssueOrPrUrl(candidate) ?? candidate;
        endIndex = pos;
        return true;
    }

    private static string? TryShortenRepoIssueOrPrUrl(string url)
    {
        var pullPrefix = $"https://github.com/{UpdateService.GitHubRepo}/pull/";
        var issuePrefix = $"https://github.com/{UpdateService.GitHubRepo}/issues/";

        string? numberPart = null;
        if (url.StartsWith(pullPrefix, StringComparison.OrdinalIgnoreCase))
        {
            numberPart = url[pullPrefix.Length..];
        }
        else if (url.StartsWith(issuePrefix, StringComparison.OrdinalIgnoreCase))
        {
            numberPart = url[issuePrefix.Length..];
        }

        if (string.IsNullOrEmpty(numberPart))
        {
            return null;
        }

        foreach (var @char in numberPart)
        {
            if (!char.IsAsciiDigit(@char))
            {
                return null;
            }
        }

        return $"#{numberPart}";
    }

    private static bool TryMatchIssueReference(string text, int startIndex, out string number, out int endIndex)
    {
        number = string.Empty;
        endIndex = startIndex;

        if (text[startIndex] is not '#')
        {
            return false;
        }

        if (startIndex > 0 && (char.IsAsciiLetterOrDigit(text[startIndex - 1]) || text[startIndex - 1] is '/' or '#' or '&' or '_'))
        {
            return false;
        }

        var pos = startIndex + 1;
        while (pos < text.Length && char.IsAsciiDigit(text[pos]))
        {
            pos++;
        }

        if (pos == startIndex + 1)
        {
            return false;
        }

        if (pos < text.Length && (char.IsAsciiLetterOrDigit(text[pos]) || text[pos] is '_'))
        {
            return false;
        }

        number = text[(startIndex + 1)..pos];
        endIndex = pos;
        return true;
    }

    private static bool TryParseTaskListItem(string itemText, out bool isChecked, out string taskText)
    {
        isChecked = false;
        taskText = string.Empty;

        if (itemText.Length >= 4 && itemText[0] is '[' && itemText[2] is ']' && itemText[3] is ' ' or '\t' &&
            itemText[1] is ' ' or 'x' or 'X')
        {
            isChecked = itemText[1] is 'x' or 'X';
            taskText = itemText[4..].TrimStart();
            return true;
        }

        return false;
    }

    private static bool TryParseTable(string[] lines, ref int lineIndex, out Table table)
    {
        table = null!;

        if (lineIndex + 1 >= lines.Length ||
            !TryParseTableRow(lines[lineIndex], out var headerCells) ||
            !TryParseTableSeparator(lines[lineIndex + 1], out var alignments) ||
            headerCells.Count != alignments.Count)
        {
            return false;
        }

        var spectreTable = new Table
        {
            Border = TableBorder.Rounded,
            BorderStyle = new Style(Color.Grey),
        };

        for (var c = 0; c < headerCells.Count; c++)
        {
            spectreTable.AddColumn(new TableColumn(new Markup($"[bold]{FormatInlineMarkdown(headerCells[c])}[/]"))
            {
                Alignment = alignments[c],
            });
        }

        lineIndex++; // consume separator line

        while (lineIndex + 1 < lines.Length)
        {
            var nextLine = lines[lineIndex + 1];
            if (string.IsNullOrWhiteSpace(nextLine) || !TryParseTableRow(nextLine, out var rowCells))
            {
                break;
            }

            lineIndex++;

            var renderableCells = new IRenderable[headerCells.Count];
            for (var c = 0; c < headerCells.Count; c++)
            {
                var cellText = c < rowCells.Count ? rowCells[c] : string.Empty;
                renderableCells[c] = new Markup(FormatInlineMarkdown(cellText));
            }

            spectreTable.AddRow(renderableCells);
        }

        table = spectreTable;
        return true;
    }

    private static bool TryParseTableRow(string line, out List<string> cells)
    {
        cells = [];

        var trimmed = line.Trim();
        if (trimmed.Length == 0 || !trimmed.Contains('|', StringComparison.Ordinal))
        {
            return false;
        }

        var parts = new List<string>();
        var current = new StringBuilder();
        var inCode = false;

        for (var i = 0; i < trimmed.Length; i++)
        {
            var @char = trimmed[i];
            if (@char is '\\' && !inCode && i + 1 < trimmed.Length && trimmed[i + 1] is '|')
            {
                current.Append('|');
                i++;
                continue;
            }

            if (@char is '`')
            {
                inCode = !inCode;
                current.Append(@char);
                continue;
            }

            if (@char is '|' && !inCode)
            {
                parts.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(@char);
        }

        parts.Add(current.ToString().Trim());

        if (trimmed.StartsWith('|') && parts.Count > 0 && parts[0].Length == 0)
        {
            parts.RemoveAt(0);
        }

        if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal) && parts.Count > 0 && parts[^1].Length == 0)
        {
            parts.RemoveAt(parts.Count - 1);
        }

        if (parts.Count == 0)
        {
            return false;
        }

        cells = parts;
        return true;
    }

    private static bool TryParseTableSeparator(string line, out List<Justify> alignments)
    {
        alignments = [];

        if (!TryParseTableRow(line, out var cells))
        {
            return false;
        }

        foreach (var cell in cells)
        {
            if (cell.Length == 0)
            {
                return false;
            }

            var startsColon = cell[0] is ':';
            var endsColon = cell[^1] is ':';
            var start = startsColon ? 1 : 0;
            var end = endsColon ? cell.Length - 1 : cell.Length;

            if (end <= start)
            {
                return false;
            }

            for (var i = start; i < end; i++)
            {
                if (cell[i] is not '-')
                {
                    return false;
                }
            }

            var justify = (startsColon, endsColon) switch
            {
                (true, true) => Justify.Center,
                (false, true) => Justify.Right,
                _ => Justify.Left,
            };
            alignments.Add(justify);
        }

        return alignments.Count > 0;
    }

    private static bool IsUnderscoreOpenBoundary(string text, int index)
        => index == 0 || !char.IsAsciiLetterOrDigit(text[index - 1]);

    private static int FindUnescaped(string text, string delimiter, int startIndex)
    {
        var searchFrom = startIndex;
        while (searchFrom < text.Length)
        {
            var idx = text.IndexOf(delimiter, searchFrom, StringComparison.Ordinal);
            if (idx < 0)
            {
                return -1;
            }

            if (!IsEscapedAt(text, idx))
            {
                return idx;
            }

            searchFrom = idx + 1;
        }

        return -1;
    }

    private static int FindUnescapedWithCloseBoundary(string text, string delimiter, int startIndex)
    {
        var searchFrom = startIndex;
        while (searchFrom < text.Length)
        {
            var idx = FindUnescaped(text, delimiter, searchFrom);
            if (idx < 0)
            {
                return -1;
            }

            var after = idx + delimiter.Length;
            if (after == text.Length || !char.IsAsciiLetterOrDigit(text[after]))
            {
                return idx;
            }

            searchFrom = idx + 1;
        }

        return -1;
    }

    private static bool IsEscapedAt(string text, int index)
    {
        var backslashes = 0;
        var pos = index - 1;
        while (pos >= 0 && text[pos] is '\\')
        {
            backslashes++;
            pos--;
        }

        return (backslashes & 1) == 1;
    }

    private static string UnescapeAsciiPunctuation(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\\' && i + 1 < text.Length && IsAsciiPunctuation(text[i + 1]))
            {
                builder.Append(text[i + 1]);
                i++;
            }
            else
            {
                builder.Append(text[i]);
            }
        }

        return builder.ToString();
    }

    private static void AppendEscapedChar(StringBuilder builder, char @char)
    {
        if (@char is '[')
        {
            builder.Append("[[");
        }
        else if (@char is ']')
        {
            builder.Append("]]");
        }
        else
        {
            builder.Append(@char);
        }
    }

    private static bool IsAsciiPunctuation(char @char)
        => @char is '!' or '"' or '#' or '$' or '%' or '&' or '\'' or '(' or ')' or '*' or '+' or ',' or '-' or '.' or '/' or ':' or ';' or '<' or '=' or '>' or '?' or '@' or '[' or '\\' or ']' or '^' or '_' or '`' or '{' or '|' or '}' or '~';

    private static bool IsSafeSpectreLinkUrl(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var @char in url)
        {
            if (char.IsWhiteSpace(@char) || char.IsControl(@char) || @char is '[' or ']')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHorizontalRule(string trimmedLine)
    {
        if (trimmedLine.Length < 3)
        {
            return false;
        }

        var marker = trimmedLine[0];
        if (marker is not ('-' or '*' or '_'))
        {
            return false;
        }

        var count = 0;
        foreach (var @char in trimmedLine)
        {
            if (@char == marker)
            {
                count++;
            }
            else if (!char.IsWhiteSpace(@char))
            {
                return false;
            }
        }

        return count >= 3;
    }

    private static bool TryParseUnorderedListItem(string rawLine, out int indentSpaces, out string itemText)
    {
        indentSpaces = 0;
        itemText = string.Empty;

        var i = 0;
        while (i < rawLine.Length && rawLine[i] is ' ' or '\t')
        {
            indentSpaces += rawLine[i] == '\t' ? 2 : 1;
            i++;
        }

        if (i + 1 < rawLine.Length && rawLine[i] is '-' or '*' or '+' && rawLine[i + 1] is ' ' or '\t')
        {
            itemText = rawLine[(i + 2)..].TrimEnd();
            return true;
        }

        return false;
    }

    private static bool TryParseOrderedListItem(string rawLine, out int indentSpaces, out string numberPrefix, out string itemText)
    {
        indentSpaces = 0;
        numberPrefix = string.Empty;
        itemText = string.Empty;

        var i = 0;
        while (i < rawLine.Length && rawLine[i] is ' ' or '\t')
        {
            indentSpaces += rawLine[i] == '\t' ? 2 : 1;
            i++;
        }

        var digitStart = i;
        while (i < rawLine.Length && char.IsAsciiDigit(rawLine[i]))
        {
            i++;
        }

        if (i > digitStart && i + 1 < rawLine.Length && rawLine[i] is '.' or ')' && rawLine[i + 1] is ' ' or '\t')
        {
            numberPrefix = rawLine[digitStart..(i + 1)];
            itemText = rawLine[(i + 2)..].TrimEnd();
            return true;
        }

        return false;
    }
}
