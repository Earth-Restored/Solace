namespace Solace.Common.Test;

public sealed class JsonTests
{
    private sealed record TestModel(string Name, int Age);

    [Test]
    public async Task SerializeAndDeserialize_RoundTripsObject()
    {
        var model = new TestModel("Alice", 30);

        var json = Json.Serialize(model);
        var deserialized = Json.Deserialize<TestModel>(json);

        await Assert.That(deserialized).IsNotNull();
        await Assert.That(deserialized!.Name).IsEqualTo("Alice");
        await Assert.That(deserialized.Age).IsEqualTo(30);
    }

    [Test]
    public async Task SerializeIndented_FormatsWithNewlines()
    {
        var model = new TestModel("Bob", 25);

        var json = Json.SerializeIndented(model);

        await Assert.That(json).Contains("\n");
    }

    [Test]
    public async Task StreamOverloads_AndCaseInsensitiveDeserialization()
    {
        var model = new TestModel("Carol", 40);
        using var ms = new MemoryStream();
        Json.SerializeIndented(ms, model);

        ms.Position = 0;
        var syncResult = Json.Deserialize<TestModel>(ms);
        await Assert.That(syncResult).IsEqualTo(model);

        ms.Position = 0;
        var asyncResult = await Json.DeserializeAsync<TestModel>(ms, CancellationToken.None);
        await Assert.That(asyncResult).IsEqualTo(model);

        var caseInsensitive = Json.Deserialize<TestModel>("""{"name":"Dave","age":50}""");
        await Assert.That(caseInsensitive).IsEqualTo(new TestModel("Dave", 50));
    }
}
