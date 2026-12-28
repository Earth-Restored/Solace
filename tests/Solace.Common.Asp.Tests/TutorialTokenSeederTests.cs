using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;

namespace Solace.Common.Asp.Tests;

public sealed class TutorialTokenSeederTests
{
    private static EarthDbContext CreateInMemoryDbContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<EarthDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new EarthDbContext(options);
        context.Database.EnsureCreated();
        return context;
    }

    [Test]
    public async Task SeedNewProfile_SeedsExpectedMilestoneATokensAndRewards()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        await using var db = CreateInMemoryDbContext(connection);

        var profile = await db.GetOrCreateAccount(Guid.CreateVersion7(), null);
        await db.SaveChangesAsync();

        await Assert.That(profile.TutorialSeeded).IsTrue();
        await Assert.That(profile.TutorialCompleted).IsFalse();

        var tokens = await db.Tokens
            .OfType<TutorialTokenEF>()
            .AsNoTracking()
            .Where(token => token.ProfileId == profile.Id)
            .ToListAsync();

        await Assert.That(tokens.Count).IsEqualTo(22);

        // Starter kit grants wooden tools, 3 cooked chicken, and 1 OOBE adventure crystal
        var starterKit = tokens.Single(token => token.Kind == TutorialTokenKindEF.OobeStarterKit);
        await Assert.That(starterKit.Rewards.Items[TutorialTokenSeeder.WoodenPickaxeId]).IsEqualTo(1);
        await Assert.That(starterKit.Rewards.Items[TutorialTokenSeeder.WoodenShovelId]).IsEqualTo(1);
        await Assert.That(starterKit.Rewards.Items[TutorialTokenSeeder.WoodenSwordId]).IsEqualTo(1);
        await Assert.That(starterKit.Rewards.Items[TutorialTokenSeeder.CookedChickenId]).IsEqualTo(3);
        await Assert.That(starterKit.Rewards.Items[TutorialTokenSeeder.AdventureCrystalOobeId]).IsEqualTo(1);

        // 3 fake tappables with distinct icons and expected rarities
        var fakeTappables = tokens.Where(token => token.Kind == TutorialTokenKindEF.OobeFakeTappable).ToList();
        await Assert.That(fakeTappables.Count).IsEqualTo(3);
        await Assert.That(fakeTappables.Count(t => t.Properties?.Icon == "genoa:tree_oak_a_tappable_map" && t.Properties?.Rarity == RarityEF.Common)).IsEqualTo(1);
        await Assert.That(fakeTappables.Count(t => t.Properties?.Icon == "genoa:chicken_tappable_map" && t.Properties?.Rarity == RarityEF.Common)).IsEqualTo(1);
        await Assert.That(fakeTappables.Count(t => t.Properties?.Icon == "genoa:chest_tappable_map" && t.Properties?.Rarity == RarityEF.Uncommon)).IsEqualTo(1);

        // OobeFreedom is NOT seeded upfront (created dynamically on OobeFakeMap redemption)
        await Assert.That(tokens.Any(token => token.Kind == TutorialTokenKindEF.OobeFreedom)).IsFalse();

        // Crafting and Smelting FTUE starter gifts
        var craftingGift = tokens.Single(token => token.Kind == TutorialTokenKindEF.FtueCraftingGift);
        await Assert.That(craftingGift.Rewards.Rubies).IsEqualTo(5);
        await Assert.That(craftingGift.Rewards.Items[TutorialTokenSeeder.CobblestoneId]).IsEqualTo(3);
        await Assert.That(craftingGift.Rewards.Items[TutorialTokenSeeder.StickId]).IsEqualTo(2);

        var smeltingGift = tokens.Single(token => token.Kind == TutorialTokenKindEF.FtueSmeltingGift);
        await Assert.That(smeltingGift.Rewards.Rubies).IsEqualTo(15);
        await Assert.That(smeltingGift.Rewards.Items[TutorialTokenSeeder.SandId]).IsEqualTo(5);
        await Assert.That(smeltingGift.Rewards.Items[TutorialTokenSeeder.CoalId]).IsEqualTo(1);
    }

    [Test]
    public async Task EnsureTutorialSeededAsync_LegacyUnseededProfile_SeedsOnceIdempotently()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        await using var db = CreateInMemoryDbContext(connection);

        var profile = await db.GetOrCreateAccount(Guid.CreateVersion7(), null);
        profile.TutorialSeeded = false;
        profile.TutorialCompleted = false;
        profile.Tokens.Clear();
        await db.SaveChangesAsync();

        var firstResult = await TutorialTokenSeeder.EnsureTutorialSeededAsync(db, profile.Id);
        await Assert.That(firstResult).IsTrue();

        var countAfterFirst = await db.Tokens.OfType<TutorialTokenEF>().CountAsync(token => token.ProfileId == profile.Id);
        await Assert.That(countAfterFirst).IsEqualTo(22);

        var secondResult = await TutorialTokenSeeder.EnsureTutorialSeededAsync(db, profile.Id);
        await Assert.That(secondResult).IsFalse();

        var countAfterSecond = await db.Tokens.OfType<TutorialTokenEF>().CountAsync(token => token.ProfileId == profile.Id);
        await Assert.That(countAfterSecond).IsEqualTo(22);
    }

    [Test]
    public async Task EnsureTutorialSeededAsync_CompletedProfile_DoesNotSeed()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        await using var db = CreateInMemoryDbContext(connection);

        var profile = await db.GetOrCreateAccount(Guid.CreateVersion7(), null);
        profile.TutorialSeeded = false;
        profile.TutorialCompleted = true;
        profile.Tokens.Clear();
        await db.SaveChangesAsync();

        var result = await TutorialTokenSeeder.EnsureTutorialSeededAsync(db, profile.Id);
        await Assert.That(result).IsFalse();

        var tokenCount = await db.Tokens.OfType<TutorialTokenEF>().CountAsync(token => token.ProfileId == profile.Id);
        await Assert.That(tokenCount).IsEqualTo(0);
    }
}
