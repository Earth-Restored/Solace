using System.Text.Json;
using Solace.Cli.Models;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Tests;

public sealed class ReleaseNotesTests
{
    [Test]
    public async Task Parse_ExtractsBreakingChangesAndUpgradeNotes_WithSubheadings()
    {
        const string body = """
            ## Breaking Changes
            - Removed legacy `FOO` variable.

            ### Configuration
            - Rename `OLD_KEY` to `NEW_KEY` in `.env`.

            ## Upgrade Notes
            - Run `solace config` after updating.

            ## What's Changed
            - Fixed a minor bug.
            """;

        var notices = ReleaseNotesParser.Parse(body);

        await Assert.That(notices.HasBreakingChanges).IsTrue();
        await Assert.That(notices.HasUpgradeNotes).IsTrue();
        await Assert.That(notices.BreakingChanges).Contains("Removed legacy `FOO` variable.");
        await Assert.That(notices.BreakingChanges).Contains("### Configuration");
        await Assert.That(notices.BreakingChanges).Contains("Rename `OLD_KEY` to `NEW_KEY`");
        await Assert.That(notices.UpgradeNotes).IsEqualTo("- Run `solace config` after updating.");
    }

    [Test]
    [Arguments("## ⚠️ Breaking Changes\n- Dropped v1 API", true, false)]
    [Arguments("### Breaking:\n- Dropped v1 API", true, false)]
    [Arguments("## 📝 Upgrade Notes\n- Check your Caddyfile", false, true)]
    [Arguments("## Things to Know\n- New default port", false, true)]
    [Arguments("### Before Updating!\n- Back up your DB", false, true)]
    [Arguments("## Migration Notes\n- Auto migration runs on start", false, true)]
    [Arguments("## Deprecations\n- Old flag will be removed", false, true)]
    [Arguments("## What's Changed\n- Just normal changes", false, false)]
    public async Task Parse_RecognizesHeadingAliasesAndOptionalEmojis(
        string body,
        bool expectedBreaking,
        bool expectedUpgrade)
    {
        var notices = ReleaseNotesParser.Parse(body);

        await Assert.That(notices.HasBreakingChanges).IsEqualTo(expectedBreaking);
        await Assert.That(notices.HasUpgradeNotes).IsEqualTo(expectedUpgrade);
    }

    [Test]
    public async Task Parse_IgnoresHeadingsInsideCodeFences_AndPreservesCodeComments()
    {
        const string body = """
            ## What's Changed
            ```markdown
            ## Breaking Changes
            - Not actually a breaking change
            ```

            ## Breaking Changes
            ```bash
            # This comment must not end the section
            solace config
            ```
            - Apply the command above.

            ## Other
            - Ignored
            """;

        var notices = ReleaseNotesParser.Parse(body);

        await Assert.That(notices.HasBreakingChanges).IsTrue();
        await Assert.That(notices.BreakingChanges).DoesNotContain("Not actually a breaking change");
        await Assert.That(notices.BreakingChanges).Contains("# This comment must not end the section");
        await Assert.That(notices.BreakingChanges).Contains("- Apply the command above.");
        await Assert.That(notices.BreakingChanges).DoesNotContain("Ignored");
    }

    [Test]
    public async Task Parse_IgnoresAlertsOutsideHeadings()
    {
        const string body = """
            > [!CAUTION]
            > This callout is outside a heading and should not be extracted.

            ## What's Changed
            > [!WARNING]
            > Also outside a breaking/upgrade heading.
            """;

        var notices = ReleaseNotesParser.Parse(body);

        await Assert.That(notices.HasAny).IsFalse();
    }

    [Test]
    public async Task SelectReleasesInRange_AggregatesIntermediateVersionsChronologically()
    {
        var v100 = new GitHubRelease { TagName = "v1.0.0" };
        var v110 = new GitHubRelease { TagName = "v1.1.0", Body = "## Upgrade Notes\n- Note 1.1" };
        var v120Pre = new GitHubRelease { TagName = "v1.2.0-pre.1", Prerelease = true, Body = "## Breaking Changes\n- Pre break" };
        var v120 = new GitHubRelease { TagName = "v1.2.0", Body = "## Breaking Changes\n- Break 1.2" };
        var v130 = new GitHubRelease { TagName = "v1.3.0", Body = "## Upgrade Notes\n- Note 1.3" };
        var v140Draft = new GitHubRelease { TagName = "v1.4.0", Draft = true };

        List<GitHubRelease> all = [v140Draft, v130, v120, v120Pre, v110, v100];

        var stableRange = UpdateService.SelectReleasesInRange(all, "v1.0.0", v130, includePrerelease: false);
        await Assert.That(stableRange.Select(r => r.TagName).ToList())
            .IsEquivalentTo(["v1.1.0", "v1.2.0", "v1.3.0"]);

        var prereleaseRange = UpdateService.SelectReleasesInRange(all, "v1.0.0", v130, includePrerelease: true);
        await Assert.That(prereleaseRange.Select(r => r.TagName).ToList())
            .IsEquivalentTo(["v1.1.0", "v1.2.0-pre.1", "v1.2.0", "v1.3.0"]);
    }

    [Test]
    public async Task SelectReleasesInRange_SameVersionOrDowngrade_ReturnsOnlyTarget()
    {
        var v110 = new GitHubRelease { TagName = "v1.1.0" };
        var v120 = new GitHubRelease { TagName = "v1.2.0" };
        List<GitHubRelease> all = [v120, v110];

        var same = UpdateService.SelectReleasesInRange(all, "v1.2.0", v120, includePrerelease: false);
        var downgrade = UpdateService.SelectReleasesInRange(all, "v1.2.0", v110, includePrerelease: false);

        await Assert.That(same.Select(r => r.TagName).ToList()).IsEquivalentTo(["v1.2.0"]);
        await Assert.That(downgrade.Select(r => r.TagName).ToList()).IsEquivalentTo(["v1.1.0"]);
    }

    [Test]
    public async Task RenderNotices_And_RenderFullReleaseNotes_EscapesBracketsAndRendersCleanly()
    {
        var release = new GitHubRelease
        {
            TagName = "v1.2.0",
            Name = "Release 1.2.0",
            HtmlUrl = "https://github.com/Earth-Restored/Solace/releases/tag/v1.2.0",
            PublishedAt = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero),
            Body = """
                ## Breaking Changes
                - Config section `[Auth]` moved to `appsettings.json` (see [docs](https://example.com/docs)).

                ## Upgrade Notes
                1. Run **solace config** to verify settings.
                2. Restart with `solace restart`.

                ## What's Changed
                - Added *markdown* rendering and ~~old~~ cleanup.
                ```json
                { "key": "[value]" }
                ```
                """,
        };

        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),
        });

        var notices = ReleaseNotesParser.CollectForReleases([release]);
        ReleaseNotesRenderer.RenderNotices(console, notices);
        ReleaseNotesRenderer.RenderFullReleaseNotes(console, [release]);

        var output = writer.ToString();
        await Assert.That(output).Contains("Breaking Changes");
        await Assert.That(output).Contains("Upgrade Notes");
        await Assert.That(output).Contains("[Auth]");
        await Assert.That(output).Contains("v1.2.0");
        await Assert.That(output).Contains("Release 1.2.0");
        await Assert.That(output).Contains("2026-12-31");
        await Assert.That(output).Contains("solace config");
        await Assert.That(output).Contains("Added markdown rendering");
        await Assert.That(output).DoesNotContain("*markdown*");
        await Assert.That(output).Contains("\"key\": \"[value]\"");

        var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        await Assert.That(lines.Any(line => line.Trim() == "What's Changed")).IsTrue();
        await Assert.That(lines.Any(line => line.Contains("• Added markdown rendering", StringComparison.Ordinal))).IsTrue();
        await Assert.That(lines.Any(line => line.Contains("1. Run solace config", StringComparison.Ordinal))).IsTrue();
        await Assert.That(lines.Any(line => line.Contains("2. Restart with solace restart.", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task FormatInlineMarkdown_RendersItalic_AndHandlesUnsafeLinkUrlsSafely()
    {
        var italic = ReleaseNotesRenderer.FormatInlineMarkdown("Use *italic* and **bold** text");
        await Assert.That(italic).IsEqualTo("Use [italic]italic[/] and [bold]bold[/] text");

        const string unsafeLinks = "See [spaces](https://example.com/a b) and [brackets](https://example.com/a]b)";
        var renderables = ReleaseNotesRenderer.RenderMarkdownToRenderables(unsafeLinks);
        await Assert.That(renderables.Count).IsEqualTo(1);

        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Write(renderables[0]);
        await Assert.That(writer.ToString()).Contains("https://example.com/a b");
    }

    [Test]
    public async Task Parse_InlineTripleBackticks_DoNotOpenCodeFence()
    {
        const string body = """
            ```solace update```

            ## Breaking Changes
            - Still parsed after inline backticks.
            """;

        var notices = ReleaseNotesParser.Parse(body);

        await Assert.That(notices.HasBreakingChanges).IsTrue();
        await Assert.That(notices.BreakingChanges).Contains("Still parsed after inline backticks.");
    }

    [Test]
    public async Task RenderFullReleaseNotes_FormatsGitHubAlertsAsPanelsWithNestedMarkdown()
    {
        var release = new GitHubRelease
        {
            TagName = "v1.0.0-pre.12",
            Prerelease = true,
            Body = """
                > [!IMPORTANT]
                > **Before Upgrading**
                > - Solace now runs using Docker and .NET 11
                > - Upgrading from `0.x.x`? Follow the [Migration Guide](https://example.com/migrate)

                ## What's New
                - Feature A
                """,
        };

        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),
        });

        ReleaseNotesRenderer.RenderFullReleaseNotes(console, [release]);

        var output = writer.ToString();
        await Assert.That(output).Contains("Important");
        await Assert.That(output).DoesNotContain("[!IMPORTANT]");
        await Assert.That(output).Contains("Before Upgrading");
        await Assert.That(output).Contains("• Solace now runs using Docker and .NET 11");
        await Assert.That(output).Contains("Migration Guide");
    }

    [Test]
    public async Task FormatInlineMarkdown_LinksGitHubMentionsAndBareUrls_WithoutMatchingEmails()
    {
        var formatted = ReleaseNotesRenderer.FormatInlineMarkdown(
            "Security fixes by @BitcoderCZ in https://github.com/Earth-Restored/Solace/pull/65 and #42 (see https://github.com/Earth-Restored/Solace/compare/v1.0.0...v1.1.0, contact admin@example.com).");

        await Assert.That(formatted).Contains("[cyan underline link=https://github.com/BitcoderCZ]@BitcoderCZ[/]");
        await Assert.That(formatted).Contains("[cyan underline link=https://github.com/Earth-Restored/Solace/pull/65]#65[/]");
        await Assert.That(formatted).Contains("[cyan underline link=https://github.com/Earth-Restored/Solace/issues/42]#42[/]");
        await Assert.That(formatted).Contains("[cyan underline link=https://github.com/Earth-Restored/Solace/compare/v1.0.0...v1.1.0]https://github.com/Earth-Restored/Solace/compare/v1.0.0...v1.1.0[/]");
        await Assert.That(formatted).Contains("admin@example.com");
        await Assert.That(formatted).DoesNotContain("link=https://github.com/example");
    }

    [Test]
    public async Task FormatInlineMarkdown_HandlesUnderscoreEmphasisBoldItalicAndBackslashEscapes()
    {
        var emphasis = ReleaseNotesRenderer.FormatInlineMarkdown(
            "***both*** ___also___ __bold__ _italic_ and snake_case_var stays intact");
        await Assert.That(emphasis).IsEqualTo(
            "[bold italic]both[/] [bold italic]also[/] [bold]bold[/] [italic]italic[/] and snake_case_var stays intact");

        var escaped = ReleaseNotesRenderer.FormatInlineMarkdown(
            @"Literal \*stars\*, \_underscores\_, \`ticks\`, \[brackets\], and \#123");
        await Assert.That(escaped).IsEqualTo(
            "Literal *stars*, _underscores_, `ticks`, [[brackets]], and #123");
    }

    [Test]
    public async Task RenderFullReleaseNotes_RendersTablesAndTaskLists()
    {
        var release = new GitHubRelease
        {
            TagName = "v1.3.0",
            Body = """
                ## Checklist
                - [x] Migrate database
                - [ ] Verify `config`

                ## Ports
                | Service | Port |
                | :--- | ---: |
                | API | `8089` |
                | CDN | `8090` |
                """,
        };

        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),
        });

        ReleaseNotesRenderer.RenderFullReleaseNotes(console, [release]);

        var output = writer.ToString();
        await Assert.That(output).Contains("☑ Migrate database");
        await Assert.That(output).Contains("☐ Verify config");
        await Assert.That(output).Contains("Service");
        await Assert.That(output).Contains("8089");
        await Assert.That(output).Contains("8090");
        await Assert.That(output).DoesNotContain("| :--- |");
    }

    [Test]
    public async Task UpdateCheckCache_DeserializesLegacyJsonWithoutNoticeFlags()
    {
        const string legacyJson = """
            {
              "lastCheckedUtc": "2026-12-31T00:00:00+00:00",
              "latestTag": "v1.2.0",
              "releaseUrl": "https://github.com/Earth-Restored/Solace/releases/tag/v1.2.0",
              "channel": "stable"
            }
            """;

        var cache = JsonSerializer.Deserialize(legacyJson, CliJsonContext.Default.UpdateCheckCache);

        await Assert.That(cache).IsNotNull();
        await Assert.That(cache!.LatestTag).IsEqualTo("v1.2.0");
        await Assert.That(cache.HasBreakingChanges).IsFalse();
        await Assert.That(cache.HasUpgradeNotes).IsFalse();
    }
}
