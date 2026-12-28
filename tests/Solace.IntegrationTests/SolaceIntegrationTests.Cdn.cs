using System.Net;
using System.Text.Json.Nodes;
using Solace.EventBus.Client;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    [Test]
    public async Task Cdn_ResourcePack_UnknownReturnsNotFound(CancellationToken cancellationToken)
    {
        using var response = await _fixture.CdnClient.GetAsync($"/availableresourcepack/resourcepacks/missing-{Guid.NewGuid():N}", cancellationToken);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Cdn_Tile_InvalidZoomReturnsBadRequest(CancellationToken cancellationToken)
    {
        using var response = await _fixture.CdnClient.GetAsync("/tile/0/0/10_20_15.png", cancellationToken);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Cdn_Tile_NegativeTileX_DoesNotCollideWithDifferentTileY(CancellationToken cancellationToken)
    {
        byte[] tileA = [0x89, 0x50, 0x4E, 0x47, 1, 1, 1, 1];
        byte[] tileB = [0x89, 0x50, 0x4E, 0x47, 2, 2, 2, 2];

        await using var handler = await _fixture.EventBus.AddRequestHandlerAsync("tile", (req, ct) =>
        {
            if (req.Type != "renderTile")
            {
                return Task.FromResult<MessagePayload?>(null);
            }

            var json = JsonNode.Parse((string)req.Data.Value!)!.AsObject();
            var x = (json["TileX"] ?? json["tileX"])!.GetValue<int>();
            var y = (json["TileY"] ?? json["tileY"])!.GetValue<int>();

            if (x == -1 && y == 100)
            {
                return Task.FromResult<MessagePayload?>(new MessagePayload(tileA));
            }

            if (x == -1 && y == 200)
            {
                return Task.FromResult<MessagePayload?>(new MessagePayload(tileB));
            }

            return Task.FromResult<MessagePayload?>(null);
        }, _ => Task.CompletedTask);

        await Task.Delay(100, cancellationToken);

        using var respA = await _fixture.CdnClient.GetAsync("/tile/0/0/-1_100_16.png", cancellationToken);
        await Assert.That(respA).IsOk();
        var bytesA = await respA.Content.ReadAsByteArrayAsync(cancellationToken);
        await Assert.That(bytesA).IsEquivalentTo(tileA);

        using var respB = await _fixture.CdnClient.GetAsync("/tile/0/0/-1_200_16.png", cancellationToken);
        await Assert.That(respB).IsOk();
        var bytesB = await respB.Content.ReadAsByteArrayAsync(cancellationToken);
        await Assert.That(bytesB).IsEquivalentTo(tileB);
    }

    [Test]
    public async Task Cdn_Tile_ConcurrentCacheMiss_DoesNotThrowDuplicateKey500(CancellationToken cancellationToken)
    {
        var tileX = Random.Shared.Next(500_000, 900_000);
        var tileY = Random.Shared.Next(500_000, 900_000);
        byte[] tilePng = [0x89, 0x50, 0x4E, 0x47, 9, 8, 7, 6];

        await using var handler = await _fixture.EventBus.AddRequestHandlerAsync("tile", async (req, ct) =>
        {
            if (req.Type != "renderTile")
            {
                return null;
            }

            var json = JsonNode.Parse((string)req.Data.Value!)!.AsObject();
            var x = (json["TileX"] ?? json["tileX"])!.GetValue<int>();
            var y = (json["TileY"] ?? json["tileY"])!.GetValue<int>();
            if (x == tileX && y == tileY)
            {
                await Task.Delay(150, ct);
                return new MessagePayload(tilePng);
            }

            return null;
        }, _ => Task.CompletedTask);

        await Task.Delay(100, cancellationToken);

        var url = $"/tile/0/0/{tileX}_{tileY}_16.png";
        var tasks = Enumerable.Range(0, 6).Select(_ => _fixture.CdnClient.GetAsync(url, cancellationToken)).ToArray();
        var responses = await Task.WhenAll(tasks);

        foreach (var resp in responses)
        {
            await Assert.That(resp).IsOk();
            var data = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
            await Assert.That(data).IsEquivalentTo(tilePng);
            resp.Dispose();
        }
    }
}
