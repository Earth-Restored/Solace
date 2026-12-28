using System.Text.Json.Nodes;
using Solace.Cli.Services;

namespace Solace.Cli.Tests;

public sealed class JsonConfigMergerTests
{
    [Test]
    public async Task TryMerge_ThreeWayObjectMerge_PreservesUserEditsAndAppliesUpstreamChanges()
    {
        const string baseJson = """
            {
              "a": 1,
              "b": 2,
              "c": 3,
              "removedUpstream": true,
              "removedByUser": true
            }
            """;

        // User edited "a", removed "removedByUser", added "userOnly"
        const string userJson = """
            {
              "a": 100,
              "b": 2,
              "c": 3,
              "removedUpstream": true,
              "userOnly": "keep-me"
            }
            """;

        // Upstream edited "b", removed "removedUpstream", added "upstreamOnly"
        const string newJson = """
            {
              "a": 1,
              "b": 200,
              "c": 3,
              "removedByUser": true,
              "upstreamOnly": "new-val"
            }
            """;

        var ok = JsonConfigMerger.TryMerge(baseJson, userJson, newJson, out var mergedJson);
        await Assert.That(ok).IsTrue();

        var node = JsonNode.Parse(mergedJson)!.AsObject();
        await Assert.That(node["a"]!.GetValue<int>()).IsEqualTo(100);
        await Assert.That(node["b"]!.GetValue<int>()).IsEqualTo(200);
        await Assert.That(node["c"]!.GetValue<int>()).IsEqualTo(3);
        await Assert.That(node["userOnly"]!.GetValue<string>()).IsEqualTo("keep-me");
        await Assert.That(node["upstreamOnly"]!.GetValue<string>()).IsEqualTo("new-val");
        await Assert.That(node.ContainsKey("removedUpstream")).IsFalse();
        await Assert.That(node.ContainsKey("removedByUser")).IsFalse();
    }

    [Test]
    public async Task TryMerge_ThreeWayArrayMerge_AppliesUpstreamDiffAndPreservesUserItems()
    {
        const string baseJson = """{"items": ["a", "b", "c"]}""";
        const string userJson = """{"items": ["a", "b", "c", "user-item"]}""";
        const string newJson = """{"items": ["a", "c", "upstream-item"]}""";

        var ok = JsonConfigMerger.TryMerge(baseJson, userJson, newJson, out var mergedJson);
        await Assert.That(ok).IsTrue();

        var items = JsonNode.Parse(mergedJson)!["items"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
        await Assert.That(items).IsEquivalentTo(["a", "c", "user-item", "upstream-item"]);
    }

    [Test]
    public async Task TryMerge_TypeChange_UsesNewUpstreamType()
    {
        const string baseJson = """{"setting": "old"}""";
        const string userJson = """{"setting": "custom"}""";
        const string newJson = """{"setting": {"nested": 42}}""";

        var ok = JsonConfigMerger.TryMerge(baseJson, userJson, newJson, out var mergedJson);
        await Assert.That(ok).IsTrue();

        var setting = JsonNode.Parse(mergedJson)!["setting"]!.AsObject();
        await Assert.That(setting["nested"]!.GetValue<int>()).IsEqualTo(42);
    }

    [Test]
    public async Task TryMerge_PreservesComments_And_ReturnsFalseOnInvalidJson()
    {
        const string baseJson = """{"min": 1, "max": 3}""";
        const string userJson = """
            {
              // User custom comment
              "min": 2,
              "max": 3
            }
            """;
        const string newJson = """
            {
              "min": 1,
              // Upstream comment
              "max": 5
            }
            """;

        var ok = JsonConfigMerger.TryMerge(baseJson, userJson, newJson, out var mergedJson);
        await Assert.That(ok).IsTrue();
        await Assert.That(mergedJson).Contains("User custom comment");
        await Assert.That(mergedJson).Contains("Upstream comment");

        await Assert.That(JsonConfigMerger.TryMerge(baseJson, "{invalid-json", newJson, out _)).IsFalse();
        await Assert.That(JsonConfigMerger.TryMerge(baseJson, userJson, "{invalid-json", out _)).IsFalse();
    }
}
