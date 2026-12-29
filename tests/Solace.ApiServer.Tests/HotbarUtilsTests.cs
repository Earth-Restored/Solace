using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Player;

namespace Solace.ApiServer.Tests;

public sealed class HotbarUtilsTests
{
    [Test]
    public async Task ApplyInventoryLimits_RejectsNegativeAndZeroStackableCounts()
    {
        var itemId = Guid.NewGuid();
        var hotbar = new HotbarEF { Id = Guid.NewGuid() };
        hotbar.Items[0] = new HotbarEF.Item(itemId, -1000, null);
        hotbar.Items[1] = new HotbarEF.Item(itemId, 500, null);
        hotbar.Items[2] = new HotbarEF.Item(itemId, 0, null);

        var stackableCounts = new Dictionary<Guid, int> { [itemId] = 10 };
        var nonStackableInstances = new Dictionary<Guid, HashSet<Guid>>();

        HotbarUtils.ApplyInventoryLimits(hotbar, stackableCounts, nonStackableInstances);

        await Assert.That(hotbar.Items[0]).IsNull();
        await Assert.That(hotbar.Items[1]).IsNotNull();
        await Assert.That(hotbar.Items[1]!.Count).IsEqualTo(10);
        await Assert.That(hotbar.Items[2]).IsNull();
    }
}
