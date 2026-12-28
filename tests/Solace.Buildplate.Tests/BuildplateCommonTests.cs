using BitcoderCZ.IO;
using Cyotek.Data.Nbt;
using Solace.Buildplate.Common;

namespace Solace.Buildplate.Tests;

public sealed class BuildplateCommonTests
{
    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "solace-bp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Test]
    public async Task ServerProperties_LoadAsync_ParsesCommentsContinuationsSeparatorsAndEscapes()
    {
        var dir = CreateTempDir();
        try
        {
            var file = new AbsoluteFile(Path.Combine(dir, "server.properties"));
            await File.WriteAllTextAsync(file.Value, """
                # comment line
                ! bang comment
                simple=value
                colon : value2
                whitespace value3
                continued = hello \
                    world
                escaped = line1\nline2\t\u0041
                emptyKey
                """);

            var props = await ServerProperties.LoadAsync(file);

            await Assert.That(props["simple"]).IsEqualTo("value");
            await Assert.That(props["colon"]).IsEqualTo("value2");
            await Assert.That(props["whitespace"]).IsEqualTo("value3");
            await Assert.That(props["continued"]).IsEqualTo("hello world");
            await Assert.That(props["escaped"]).IsEqualTo("line1\nline2\tA");
            await Assert.That(props["emptyKey"]).IsEqualTo("");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ServerProperties_SaveAsync_RoundTripsSpecialCharacters()
    {
        var dir = CreateTempDir();
        try
        {
            var file = new AbsoluteFile(Path.Combine(dir, "roundtrip.properties"));
            var props = new ServerProperties
            {
                ["path"] = @"C:\Users\Solace\world",
                ["multiline"] = "line1\nline2\r\n\ttab",
                ["key=with:chars"] = " leading space",
                ["trailing\\"] = "ends-with-slash\\",
            };

            await props.SaveAsync(file);
            var reloaded = await ServerProperties.LoadAsync(file);

            await Assert.That(reloaded["path"]).IsEqualTo(@"C:\Users\Solace\world");
            await Assert.That(reloaded["multiline"]).IsEqualTo("line1\nline2\r\n\ttab");
            await Assert.That(reloaded["key=with:chars"]).IsEqualTo(" leading space");
            await Assert.That(reloaded["trailing\\"]).IsEqualTo("ends-with-slash\\");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task LevelDatUtils_Create_BuildsExpectedNbtStructure()
    {
        var survivalNight = LevelDatUtils.Create(survival: true, night: true, spawnChunkRadius: 2);
        await Assert.That(survivalNight.Name).IsEqualTo("Data");
        await Assert.That(((TagInt)survivalNight.Value["GameType"]).Value).IsEqualTo(0);
        await Assert.That(((TagInt)survivalNight.Value["DayTime"]).Value).IsEqualTo(18000);

        var gameRules = (TagCompound)survivalNight.Value["GameRules"];
        await Assert.That(((TagString)gameRules.Value["spawnChunkRadius"]).Value).IsEqualTo("2");
        await Assert.That(((TagString)gameRules.Value["keepInventory"]).Value).IsEqualTo("true");

        var creativeDay = LevelDatUtils.Create(survival: false, night: false, spawnChunkRadius: 0);
        await Assert.That(((TagInt)creativeDay.Value["GameType"]).Value).IsEqualTo(1);
        await Assert.That(((TagInt)creativeDay.Value["DayTime"]).Value).IsEqualTo(6000);
    }

    [Test]
    public async Task Constants_ServerStartedRegex_MatchesExpectedLine()
    {
        var match = Constants.GetServerStartedRegex().Match("[12:34:56] [Server thread/INFO]: Done (2.345s)! For help, type \"help\"");
        await Assert.That(match.Success).IsTrue();
        await Assert.That(match.Groups["time"].Value).IsEqualTo("2.345s");

        await Assert.That(Constants.GetServerStartedRegex().IsMatch("Loading world...")).IsFalse();
    }
}
