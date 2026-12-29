using System.CommandLine;
using System.Text.Json;
using Solace.Cli.Commands;
using Solace.Cli.Models;
using Solace.Cli.Services;

namespace Solace.Cli.Tests;

[NotInParallel]
public sealed class SyncStaticDataTests
{
    [Test]
    public async Task SyncStaticDataCommand_IsHidden_AndSyncsFromStagedDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "solace-sync-cmd-" + Guid.NewGuid().ToString("N"));
        var workingDir = Path.Combine(root, "install");
        var stagedStaticData = Path.Combine(root, "staged", "staticdata");
        var newManifestPath = Path.Combine(root, "staged", "release.json");

        Directory.CreateDirectory(Path.Combine(workingDir, "staticdata", "catalog"));
        Directory.CreateDirectory(Path.Combine(stagedStaticData, "catalog"));

        try
        {
            await File.WriteAllTextAsync(Path.Combine(workingDir, "staticdata", "catalog", "stale.json"), "old");
            await File.WriteAllTextAsync(Path.Combine(stagedStaticData, "catalog", "fresh.json"), "new");

            var oldManifest = new ReleaseManifest(
                "1.0.0", "stable", "oldcommit", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["catalog/stale.json"] = "h-old",
                });
            var newManifest = new ReleaseManifest(
                "1.0.1", "stable", "newcommit", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["catalog/fresh.json"] = "h-new",
                });

            await File.WriteAllTextAsync(
                Path.Combine(workingDir, "release.json"),
                JsonSerializer.Serialize(oldManifest, CliJsonContext.Default.ReleaseManifest));
            await File.WriteAllTextAsync(
                newManifestPath,
                JsonSerializer.Serialize(newManifest, CliJsonContext.Default.ReleaseManifest));

            var command = SyncStaticDataCommand.CreateCommand();
            await Assert.That(command.Hidden).IsTrue();

            var rootCommand = new RootCommand { command };
            var exitCode = await rootCommand.Parse(
            [
                SyncStaticDataCommand.CommandName,
                SyncStaticDataCommand.SourceOptionName, stagedStaticData,
                SyncStaticDataCommand.WorkingDirOptionName, workingDir,
                SyncStaticDataCommand.NewManifestOptionName, newManifestPath,
            ]).InvokeAsync();

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(File.Exists(Path.Combine(workingDir, "staticdata", "catalog", "fresh.json"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(workingDir, "staticdata", "catalog", "stale.json"))).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task SyncStaticDataAsync_DelegatesToNewCliExecutable_WhenSupported()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "solace-sync-delegate-" + Guid.NewGuid().ToString("N"));
        var workingDir = Path.Combine(root, "install");
        var stagedStaticData = Path.Combine(root, "staged", "staticdata");
        var newManifestPath = Path.Combine(root, "staged", "release.json");
        var fakeCli = Path.Combine(root, "solace");
        var markerFile = Path.Combine(root, "invoked.txt");

        Directory.CreateDirectory(workingDir);
        Directory.CreateDirectory(stagedStaticData);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(stagedStaticData, "item.txt"), "payload");
            var newManifest = new ReleaseManifest(
                "1.0.1", "stable", "newcommit", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["item.txt"] = "h1",
                });
            await File.WriteAllTextAsync(
                newManifestPath,
                JsonSerializer.Serialize(newManifest, CliJsonContext.Default.ReleaseManifest));

            var script = $"""
                #!/bin/sh
                if [ "$2" = "--help" ]; then
                    echo "Options: --source --working-dir --new-manifest"
                    exit 0
                fi
                printf '%s\n' "$@" > "{markerFile}"
                exit 0
                """;
            await File.WriteAllTextAsync(fakeCli, script);
            File.SetUnixFileMode(fakeCli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var ok = await UpdateService.SyncStaticDataAsync(
                fakeCli,
                stagedStaticData,
                workingDir,
                newManifestPath,
                installedManifest: null,
                newManifest);

            await Assert.That(ok).IsTrue();
            await Assert.That(File.Exists(markerFile)).IsTrue();
            // Fake CLI did not copy files; verifying target file is absent proves in-process fallback did not run
            await Assert.That(File.Exists(Path.Combine(workingDir, "staticdata", "item.txt"))).IsFalse();

            var args = await File.ReadAllLinesAsync(markerFile);
            await Assert.That(args).IsEquivalentTo(
            [
                SyncStaticDataCommand.CommandName,
                SyncStaticDataCommand.SourceOptionName, stagedStaticData,
                SyncStaticDataCommand.WorkingDirOptionName, workingDir,
                SyncStaticDataCommand.NewManifestOptionName, newManifestPath,
            ]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task SyncStaticDataAsync_ReturnsFalse_WhenNewCliFails()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "solace-sync-fail-" + Guid.NewGuid().ToString("N"));
        var workingDir = Path.Combine(root, "install");
        var stagedStaticData = Path.Combine(root, "staged", "staticdata");
        var newManifestPath = Path.Combine(root, "staged", "release.json");
        var fakeCli = Path.Combine(root, "solace");

        Directory.CreateDirectory(workingDir);
        Directory.CreateDirectory(stagedStaticData);

        try
        {
            var newManifest = new ReleaseManifest(
                "1.0.1", "stable", "newcommit", DateTimeOffset.UtcNow,
                []);
            await File.WriteAllTextAsync(
                newManifestPath,
                JsonSerializer.Serialize(newManifest, CliJsonContext.Default.ReleaseManifest));

            const string script = """
                #!/bin/sh
                if [ "$2" = "--help" ]; then
                    echo "Options: --source --working-dir --new-manifest"
                    exit 0
                fi
                exit 2
                """;
            await File.WriteAllTextAsync(fakeCli, script);
            File.SetUnixFileMode(fakeCli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var ok = await UpdateService.SyncStaticDataAsync(
                fakeCli,
                stagedStaticData,
                workingDir,
                newManifestPath,
                installedManifest: null,
                newManifest);

            await Assert.That(ok).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task SyncStaticDataAsync_FallsBackInProcess_WhenCliDoesNotSupportCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "solace-sync-fallback-" + Guid.NewGuid().ToString("N"));
        var workingDir = Path.Combine(root, "install");
        var stagedStaticData = Path.Combine(root, "staged", "staticdata");
        var newManifestPath = Path.Combine(root, "staged", "release.json");
        var oldCli = Path.Combine(root, "solace");

        Directory.CreateDirectory(workingDir);
        Directory.CreateDirectory(stagedStaticData);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(stagedStaticData, "item.txt"), "payload");
            var newManifest = new ReleaseManifest(
                "1.0.1", "stable", "newcommit", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["item.txt"] = "h1",
                });
            await File.WriteAllTextAsync(
                newManifestPath,
                JsonSerializer.Serialize(newManifest, CliJsonContext.Default.ReleaseManifest));

            const string script = """
                #!/bin/sh
                echo "Solace server management CLI"
                exit 0
                """;
            await File.WriteAllTextAsync(oldCli, script);
            File.SetUnixFileMode(oldCli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var ok = await UpdateService.SyncStaticDataAsync(
                oldCli,
                stagedStaticData,
                workingDir,
                newManifestPath,
                installedManifest: null,
                newManifest);

            await Assert.That(ok).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(workingDir, "staticdata", "item.txt"))).IsEqualTo("payload");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task SyncStaticDataAsync_RunsBuiltCliExecutableEndToEnd()
    {
        var cliAssemblyPath = typeof(SyncStaticDataCommand).Assembly.Location;
        var cliExePath = Path.ChangeExtension(cliAssemblyPath, OperatingSystem.IsWindows() ? ".exe" : null);
        if (!File.Exists(cliExePath))
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "solace-sync-e2e-" + Guid.NewGuid().ToString("N"));
        var workingDir = Path.Combine(root, "install");
        var stagedStaticData = Path.Combine(root, "staged", "staticdata");
        var newManifestPath = Path.Combine(root, "staged", "release.json");

        Directory.CreateDirectory(workingDir);
        Directory.CreateDirectory(Path.Combine(stagedStaticData, "catalog"));

        try
        {
            await File.WriteAllTextAsync(Path.Combine(stagedStaticData, "catalog", "items.json"), "{\"ok\":true}");
            var newManifest = new ReleaseManifest(
                "1.0.1", "stable", "newcommit", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["catalog/items.json"] = "h1",
                });
            await File.WriteAllTextAsync(
                newManifestPath,
                JsonSerializer.Serialize(newManifest, CliJsonContext.Default.ReleaseManifest));

            var supported = await UpdateService.SupportsStaticDataSyncAsync(cliExePath);
            await Assert.That(supported).IsTrue();

            var ok = await UpdateService.SyncStaticDataAsync(
                cliExePath,
                stagedStaticData,
                workingDir,
                newManifestPath,
                installedManifest: null,
                newManifest);

            await Assert.That(ok).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(workingDir, "staticdata", "catalog", "items.json"))).IsEqualTo("{\"ok\":true}");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
