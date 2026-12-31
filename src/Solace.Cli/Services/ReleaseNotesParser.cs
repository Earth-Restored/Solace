using System.Text;
using Solace.Cli.Models;

namespace Solace.Cli.Services;

internal static class ReleaseNotesParser
{
    private enum NoticeSectionKind
    {
        None,
        BreakingChanges,
        UpgradeNotes,
    }

    public static ReleaseNotices Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return ReleaseNotices.Empty;
        }

        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var breakingSections = new List<string>();
        var upgradeSections = new List<string>();

        var currentKind = NoticeSectionKind.None;
        var currentLevel = 0;
        var currentLines = new List<string>();
        var inCodeFence = false;
        var fenceChar = '\0';
        var fenceLength = 0;

        foreach (var line in lines)
        {
            if (TryMatchFence(line, out var matchedChar, out var matchedLen))
            {
                if (!inCodeFence)
                {
                    inCodeFence = true;
                    fenceChar = matchedChar;
                    fenceLength = matchedLen;
                }
                else if (matchedChar == fenceChar && matchedLen >= fenceLength && line.Trim().Trim(matchedChar).Length is 0)
                {
                    inCodeFence = false;
                }

                if (currentKind is not NoticeSectionKind.None)
                {
                    currentLines.Add(line);
                }

                continue;
            }

            if (!inCodeFence && TryParseHeading(line, out var level, out var title))
            {
                var matchedKind = level is 2 or 3 ? ClassifyHeading(title) : NoticeSectionKind.None;

                if (currentKind is not NoticeSectionKind.None && (level <= currentLevel || matchedKind is not NoticeSectionKind.None))
                {
                    FlushSection(currentKind, currentLines, breakingSections, upgradeSections);
                    currentKind = NoticeSectionKind.None;
                    currentLevel = 0;
                }

                if (matchedKind is not NoticeSectionKind.None)
                {
                    currentKind = matchedKind;
                    currentLevel = level;
                    continue;
                }
            }

            if (currentKind is not NoticeSectionKind.None)
            {
                currentLines.Add(line);
            }
        }

        if (currentKind is not NoticeSectionKind.None)
        {
            FlushSection(currentKind, currentLines, breakingSections, upgradeSections);
        }

        var breaking = breakingSections.Count > 0 ? string.Join("\n\n", breakingSections) : null;
        var upgrade = upgradeSections.Count > 0 ? string.Join("\n\n", upgradeSections) : null;
        return new ReleaseNotices(breaking, upgrade);
    }

    public static List<VersionedReleaseNotices> CollectForReleases(IReadOnlyList<GitHubRelease> releases)
    {
        var results = new List<VersionedReleaseNotices>();
        foreach (var release in releases)
        {
            var notices = Parse(release.Body);
            if (notices.HasAny)
            {
                results.Add(new VersionedReleaseNotices(release.TagName, notices));
            }
        }

        return results;
    }

    private static void FlushSection(NoticeSectionKind kind, List<string> lines, List<string> breakingSections, List<string> upgradeSections)
    {
        var start = 0;
        while (start < lines.Count && string.IsNullOrWhiteSpace(lines[start]))
        {
            start++;
        }

        var end = lines.Count - 1;
        while (end >= start && string.IsNullOrWhiteSpace(lines[end]))
        {
            end--;
        }

        if (start <= end)
        {
            var builder = new StringBuilder();
            for (var i = start; i <= end; i++)
            {
                if (i > start)
                {
                    builder.Append('\n');
                }

                builder.Append(lines[i].TrimEnd());
            }

            var content = builder.ToString();
            if (kind is NoticeSectionKind.BreakingChanges)
            {
                breakingSections.Add(content);
            }
            else if (kind is NoticeSectionKind.UpgradeNotes)
            {
                upgradeSections.Add(content);
            }
        }

        lines.Clear();
    }

    internal static bool TryParseHeading(string line, out int level, out string title)
    {
        level = 0;
        title = string.Empty;

        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '#')
        {
            return false;
        }

        var hashes = 0;
        while (hashes < trimmed.Length && trimmed[hashes] == '#')
        {
            hashes++;
        }

        if (hashes is < 1 or > 6)
        {
            return false;
        }

        if (hashes < trimmed.Length && trimmed[hashes] is not (' ' or '\t'))
        {
            return false;
        }

        var rest = trimmed[hashes..].Trim();
        // Strip optional closing ATX hashes (e.g. "## Heading ##")
        var end = rest.Length;
        while (end > 0 && rest[end - 1] == '#')
        {
            end--;
        }

        if (end < rest.Length && (end is 0 || rest[end - 1] is ' ' or '\t'))
        {
            rest = rest[..end].TrimEnd();
        }

        if (rest.Length is 0)
        {
            return false;
        }

        level = hashes;
        title = rest;
        return true;
    }

    internal static bool TryMatchFence(string line, out char fenceChar, out int length)
    {
        fenceChar = '\0';
        length = 0;

        var trimmed = line.TrimStart();
        if (trimmed.Length < 3 || trimmed[0] is not ('`' or '~'))
        {
            return false;
        }

        var @char = trimmed[0];
        var count = 0;
        while (count < trimmed.Length && trimmed[count] == @char)
        {
            count++;
        }

        if (count < 3)
        {
            return false;
        }

        // CommonMark: backtick fence info strings cannot contain backticks (prevents inline ```code``` from opening a fence)
        if (@char is '`' && trimmed.AsSpan(count).Contains('`'))
        {
            return false;
        }

        fenceChar = @char;
        length = count;
        return true;
    }

    private static NoticeSectionKind ClassifyHeading(string rawTitle)
    {
        var normalized = NormalizeHeadingTitle(rawTitle);
        return normalized switch
        {
            "breaking changes" or "breaking change" or "breaking" => NoticeSectionKind.BreakingChanges,
            "upgrade notes"
                or "upgrade note"
                or "migration notes"
                or "migration note"
                or "before updating"
                or "things to know"
                or "important"
                or "update notes"
                or "update note"
                or "deprecations" => NoticeSectionKind.UpgradeNotes,
            _ => NoticeSectionKind.None,
        };
    }

    private static string NormalizeHeadingTitle(string rawTitle)
    {
        // Strip leading non-alphanumeric characters
        var start = 0;
        while (start < rawTitle.Length && !char.IsAsciiLetterOrDigit(rawTitle[start]))
        {
            start++;
        }

        var end = rawTitle.Length;
        while (end > start && !char.IsAsciiLetterOrDigit(rawTitle[end - 1]))
        {
            end--;
        }

        if (start >= end)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(end - start);
        var previousSpace = false;
        for (var i = start; i < end; i++)
        {
            var @char = rawTitle[i];
            if (char.IsWhiteSpace(@char))
            {
                if (!previousSpace)
                {
                    builder.Append(' ');
                    previousSpace = true;
                }
            }
            else
            {
                builder.Append(char.ToLowerInvariant(@char));
                previousSpace = false;
            }
        }

        return builder.ToString();
    }
}
