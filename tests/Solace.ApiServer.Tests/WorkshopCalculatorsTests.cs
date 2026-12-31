using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Player;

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

    [Test]
    public async Task Calculators_CalculateFinishPrice_DoesNotOverflowNegativeForHugeDurations()
    {
        var hugeDuration = TimeSpan.FromDays(365 * 200);

        var craftingPrice = CraftingCalculator.CalculateFinishPrice(hugeDuration);
        await Assert.That(craftingPrice.Price).IsEqualTo(int.MaxValue);

        var smeltingPrice = SmeltingCalculator.CalculateFinishPrice(hugeDuration);
        await Assert.That(smeltingPrice.Price).IsEqualTo(int.MaxValue);
    }

    [Test]
    public async Task Rubies_Spend_RejectsNegativeAmount()
    {
        var rubies = new Rubies(purchased: 10, earned: 5);

        await Assert.That(() => rubies.Spend(-1)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => rubies.Spend(int.MinValue)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(rubies.Purchased).IsEqualTo(10);
        await Assert.That(rubies.Earned).IsEqualTo(5);
    }
}
