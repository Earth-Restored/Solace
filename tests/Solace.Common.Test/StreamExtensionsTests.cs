using System.Text;
using System.Text.Json.Serialization;
using Solace.Common.Utils;

namespace Solace.Common.Test;

public sealed partial class StreamExtensionsTests
{
    public sealed record SamplePayload(int Version);

    [JsonSerializable(typeof(SamplePayload))]
    private sealed partial class TestJsonContext : JsonSerializerContext;

    [Test]
    public async Task ReadAsString_ReadsFullStreamContent()
    {
        var text = "Hello, Solace!";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));

        var result = await stream.ReadAsString();

        await Assert.That(result).IsEqualTo(text);
    }

    [Test]
    public async Task AsJsonAsync_DeserializesWithJsonTypeInfo()
    {
        var json = """{"Version":2}""";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var result = await stream.AsJsonAsync(TestJsonContext.Default.SamplePayload, CancellationToken.None);

        await Assert.That(result).IsNotNull();
        await Assert.That(result!.Version).IsEqualTo(2);
    }
}
