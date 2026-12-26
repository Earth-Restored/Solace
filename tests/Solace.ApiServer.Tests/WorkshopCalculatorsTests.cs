using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Tests;

public sealed class WorkshopCalculatorsTests
{
    [Test]
    public async Task CraftingCalculator_CalculateFinishPrice_And_UnlockPrice()
    {
        var zero = CraftingCalculator.CalculateFinishPrice(TimeSpan.Zero);
        await Assert.That(zero.Price).IsEqualTo(0);

        var exactTen = CraftingCalculator.CalculateFinishPrice(TimeSpan.FromSeconds(10));
        await Assert.That(exactTen.Price).IsEqualTo(5);

        var eleven = CraftingCalculator.CalculateFinishPrice(TimeSpan.FromSeconds(11));
        await Assert.That(eleven.Price).IsEqualTo(10);

        await Assert.That(() => CraftingCalculator.CalculateFinishPrice(TimeSpan.FromSeconds(-1)))
            .Throws<ArgumentException>();

        await Assert.That(CraftingCalculator.CalculateUnlockPrice(1)).IsEqualTo(5);
        await Assert.That(CraftingCalculator.CalculateUnlockPrice(2)).IsEqualTo(10);
        await Assert.That(CraftingCalculator.CalculateUnlockPrice(3)).IsEqualTo(15);
        await Assert.That(() => CraftingCalculator.CalculateUnlockPrice(0)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => CraftingCalculator.CalculateUnlockPrice(4)).Throws<ArgumentOutOfRangeException>();
    }
}
