using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging;
using Solace.Buildplate.Launcher;
using Solace.Buildplate.ServerSetup;
using Solace.Buildplate.Updater;

namespace Solace.Buildplate.Tests;

public sealed class BuildplateServicesTests
{
    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Test]
    public async Task SubprocessLogger_Forward_MapsJavaLogLevelsCorrectly()
    {
        var logger = new RecordingLogger();
        var sub = new SubprocessLogger(logger);

        sub.Forward(null, false);
        sub.Forward("", true);
        sub.Forward("SLF4J: Failed to load class", isErrorStream: true);
        sub.Forward("[12:00:00] [Server thread/INFO]: Started", isErrorStream: false);
        sub.Forward("[12:00:00] [Server thread/WARN]: Low memory", isErrorStream: false);
        sub.Forward("[12:00:00] [Server thread/ERROR]: Crash", isErrorStream: false);
        sub.Forward("[12:00:00] [Server thread/FATAL]: Boom", isErrorStream: false);
        sub.Forward("DEBUG: trace info", isErrorStream: false);
        sub.Forward("TRACE: fine", isErrorStream: false);
        sub.Forward("plain stderr line", isErrorStream: true);
        sub.Forward("plain stdout line", isErrorStream: false);

        await Assert.That(logger.Entries.Select(e => e.Level).ToArray()).IsEquivalentTo(
        [
            LogLevel.Warning,
            LogLevel.Information,
            LogLevel.Warning,
            LogLevel.Error,
            LogLevel.Critical,
            LogLevel.Debug,
            LogLevel.Trace,
            LogLevel.Error,
            LogLevel.Information,
        ]);
    }

    [Test]
    public async Task SetupService_TryGetFabricLoaderVersion_ParsesValidMissingAndMalformedJars()
    {
        var dir = Path.Combine(Path.GetTempPath(), "solace-setup-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var validJar = Path.Combine(dir, "valid.jar");
            using (var zip = ZipFile.Open(validJar, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("install.properties");
                using var s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes("fabric-loader-version=0.20.1\n"));
            }

            await Assert.That(SetupService.TryGetFabricLoaderVersion(validJar, out var version)).IsTrue();
            await Assert.That(version).IsEqualTo(new Version(0, 20, 1));

            var noPropsJar = Path.Combine(dir, "noprops.jar");
            using (var zip = ZipFile.Open(noPropsJar, ZipArchiveMode.Create))
            {
                zip.CreateEntry("META-INF/MANIFEST.MF");
            }

            await Assert.That(SetupService.TryGetFabricLoaderVersion(noPropsJar, out _)).IsFalse();
            await Assert.That(SetupService.TryGetFabricLoaderVersion(Path.Combine(dir, "missing.jar"), out _)).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task BuildplateUpdater_GetChunksLoadedRegex_MatchesExpectedOutput()
    {
        var match = BuildplateUpdater.GetChunksLoadedRegex().Match("[Server thread/INFO]: Marked 16 chunks in minecraft:overworld from [-2, -2] to [1, 1] to be force loaded");
        await Assert.That(match.Success).IsTrue();
        await Assert.That(match.Groups["x1"].Value).IsEqualTo("-2");
        await Assert.That(match.Groups["y1"].Value).IsEqualTo("-2");
        await Assert.That(match.Groups["x2"].Value).IsEqualTo("1");
        await Assert.That(match.Groups["y2"].Value).IsEqualTo("1");
    }
}
