using Solace.ApiServer.Features.Store;
using Solace.ApiServer.Types.Store;

namespace Solace.ApiServer.Tests;

public sealed class StoreItemInfoTests
{
    [Test]
    public async Task ClampRequest_ClampsOversizedBatchInsteadOfDroppingAll()
    {
        var oversized = Enumerable.Range(0, GetStoreItemInfo.MaxBatchSize + 25)
            .Select(index => new StoreItemInfoRequest(Guid.NewGuid().ToString(), "Buildplates", 1))
            .ToArray();

        var clamped = GetStoreItemInfo.ClampRequest(oversized);

        await Assert.That(clamped.Length).IsEqualTo(GetStoreItemInfo.MaxBatchSize);
        await Assert.That(clamped[0].Id).IsEqualTo(oversized[0].Id);
        await Assert.That(clamped[^1].Id).IsEqualTo(oversized[GetStoreItemInfo.MaxBatchSize - 1].Id);
    }
}
