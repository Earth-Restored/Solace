using Solace.Cli.Services;

namespace Solace.Cli.Tests;

public sealed class EnvFileTests
{
    [Test]
    public async Task ParseSetAndSave_PreservesCommentsAndValues()
    {
        var dir = Path.Combine(Path.GetTempPath(), "solace-env-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var envPath = Path.Combine(dir, ".env");
            await File.WriteAllTextAsync(envPath, """
                # Primary port
                PORT=8080

                QUOTED="hello world"
                EMPTY=
                """);

            var env = await EnvFile.LoadOrCreateAsync(envPath);
            await Assert.That(env.GetOrDefault("PORT")).IsEqualTo("8080");
            await Assert.That(env.GetOrDefault("QUOTED")).IsEqualTo("hello world");
            await Assert.That(env.GetOrDefault("EMPTY", "fallback")).IsEqualTo("fallback");

            env.SetIfEmpty("PORT", "9999"); // should not overwrite existing non-empty
            env.SetIfEmpty("EMPTY", "filled");
            env.Set("NEW_KEY", "new-val", "Added key");

            await env.SaveAsync(envPath);

            var reloaded = await EnvFile.LoadOrCreateAsync(envPath);
            await Assert.That(reloaded.GetOrDefault("PORT")).IsEqualTo("8080");
            await Assert.That(reloaded.GetOrDefault("EMPTY")).IsEqualTo("filled");
            await Assert.That(reloaded.GetOrDefault("NEW_KEY")).IsEqualTo("new-val");

            var rawText = await File.ReadAllTextAsync(envPath);
            await Assert.That(rawText).Contains("# Primary port");
            await Assert.That(rawText).Contains("# Added key");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
