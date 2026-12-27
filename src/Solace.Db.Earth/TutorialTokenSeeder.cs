using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth.Models;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;

namespace Solace.Db.Earth;

public static class TutorialTokenSeeder
{
    public static readonly Guid WoodenPickaxeId = Guid.Parse("730573d1-ba59-4fd4-89e0-85d4647466c2");
    public static readonly Guid WoodenShovelId = Guid.Parse("b6dd1cb9-cd05-4a90-ba32-7b18246dd5f1");
    public static readonly Guid WoodenSwordId = Guid.Parse("cd132152-9966-4050-904e-6ae6ffb885bb");
    public static readonly Guid CookedChickenId = Guid.Parse("20dbd5fc-06b7-1aa1-5943-7ddaa2061e6a");
    public static readonly Guid AdventureCrystalOobeId = Guid.Parse("b46ac8e2-6a31-5fb4-2217-cf9ff019d05c");
    public static readonly Guid OakLogId = Guid.Parse("a1bf49f9-1f1f-2a4d-5f7b-c0c5ba833068");
    public static readonly Guid AppleId = Guid.Parse("bd3db2c5-1dbd-8f99-9064-4547590523ef");
    public static readonly Guid ChickenMobId = Guid.Parse("a30a9a67-c6dd-3d58-5828-43bfda5e3ad3");
    public static readonly Guid DirtId = Guid.Parse("f0617d6a-c35a-5177-fcf2-95f67d79196d");
    public static readonly Guid OakPlanksId = Guid.Parse("ab844b9a-055f-55c2-a708-40245a6d81cb");
    public static readonly Guid AdventureCrystalCommonId = Guid.Parse("4f16a053-4929-263a-c91a-29663e29df76");
    public static readonly Guid CobblestoneId = Guid.Parse("eead8c3f-638b-91fa-6e0a-f99f6906dd56");
    public static readonly Guid StickId = Guid.Parse("a278b35c-297d-f144-8625-be5fe5d46143");
    public static readonly Guid SandId = Guid.Parse("5b81110c-1152-d4d4-a7c6-849fe93795d8");
    public static readonly Guid CoalId = Guid.Parse("d7ba8872-ed17-2591-a353-4705c77dfd4d");

    public static readonly TutorialTokenKindEF[] LinearOobeKinds =
    [
        TutorialTokenKindEF.OobePermissions,
        TutorialTokenKindEF.OobeStarterKit,
        TutorialTokenKindEF.OobeAdventureSpawnCrystal,
        TutorialTokenKindEF.OobeAdventureInAr,
        TutorialTokenKindEF.OobeFakeTappable,
        TutorialTokenKindEF.OobeChallenges,
        TutorialTokenKindEF.OobeJournal,
        TutorialTokenKindEF.OobeFakeMap,
        TutorialTokenKindEF.OobeRequestPermissionLocation,
        TutorialTokenKindEF.OobeFreedom,
    ];

    public static List<TutorialTokenEF> CreateMilestoneATokens(Guid profileId)
        => [
            new TutorialTokenEF(
                profileId,
                TutorialTokenKindEF.OobeStarterKit,
                TokenLifetimeEF.Persistent,
                rewards: CreateRewards(items: new Dictionary<Guid, int>
                {
                    [WoodenPickaxeId] = 1,
                    [WoodenShovelId] = 1,
                    [WoodenSwordId] = 1,
                    [CookedChickenId] = 3,
                    [AdventureCrystalOobeId] = 1,
                })),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.OobeAdventureSpawnCrystal, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.OobeAdventureInAr, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(
                profileId,
                TutorialTokenKindEF.OobeFakeTappable,
                TokenLifetimeEF.Persistent,
                properties: new TutorialTokenProperties(Icon: "genoa:tree_oak_a_tappable_map", Rarity: RarityEF.Common),
                rewards: CreateRewards(experiencePoints: 10, items: new Dictionary<Guid, int>
                {
                    [OakLogId] = 4,
                    [AppleId] = 2,
                })),
            new TutorialTokenEF(
                profileId,
                TutorialTokenKindEF.OobeFakeTappable,
                TokenLifetimeEF.Persistent,
                properties: new TutorialTokenProperties(Icon: "genoa:chicken_tappable_map", Rarity: RarityEF.Common),
                rewards: CreateRewards(experiencePoints: 10, items: new Dictionary<Guid, int>
                {
                    [ChickenMobId] = 1,
                })),
            new TutorialTokenEF(
                profileId,
                TutorialTokenKindEF.OobeFakeTappable,
                TokenLifetimeEF.Persistent,
                properties: new TutorialTokenProperties(Icon: "genoa:chest_tappable_map", Rarity: RarityEF.Uncommon),
                rewards: CreateRewards(rubies: 5, experiencePoints: 15, items: new Dictionary<Guid, int>
                {
                    [OakPlanksId] = 6,
                    [DirtId] = 6,
                })),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.OobeChallengesVisible, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.OobeChallenges, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.OobeJournal, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.OobeFakeMap, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.OobeRequestPermissionLocation, TokenLifetimeEF.Persistent),

            new TutorialTokenEF(
                profileId,
                TutorialTokenKindEF.FtueCraftingGift,
                TokenLifetimeEF.Persistent,
                rewards: CreateRewards(rubies: 5, items: new Dictionary<Guid, int>
                {
                    [CobblestoneId] = 3,
                    [StickId] = 2,
                })),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FtueCraftingCraft, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FtueCraftingCollect, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(
                profileId,
                TutorialTokenKindEF.FtueSmeltingGift,
                TokenLifetimeEF.Persistent,
                rewards: CreateRewards(rubies: 15, items: new Dictionary<Guid, int>
                {
                    [SandId] = 5,
                    [CoalId] = 1,
                })),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FtueSmeltingSmelt, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FtueSmeltingCollect, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FirstTimeVisitedStore, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FtueAdventures, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FtueCrystalActivation, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FtueAdventureCrystalPreview, TokenLifetimeEF.Persistent),
            new TutorialTokenEF(profileId, TutorialTokenKindEF.FtueAdventureArPlacement, TokenLifetimeEF.Persistent),
        ];

    public static TutorialTokenEF CreateOobeFreedomToken(Guid profileId)
        => new(
            profileId,
            TutorialTokenKindEF.OobeFreedom,
            TokenLifetimeEF.Persistent,
            rewards: CreateRewards(items: new Dictionary<Guid, int>
            {
                [AdventureCrystalCommonId] = 1,
            }));

    public static void SeedNewProfile(ProfileEF account)
    {
        account.TutorialSeeded = true;
        foreach (var token in CreateMilestoneATokens(account.Id))
        {
            account.Tokens.Add(token);
        }
    }

    public static async Task<bool> EnsureTutorialSeededAsync(EarthDbContext earthDb, Guid profileId, CancellationToken cancellationToken = default)
    {
        var needsSeeding = await earthDb.Profiles
            .AsNoTracking()
            .AnyAsync(profile => profile.Id == profileId && !profile.TutorialSeeded && !profile.TutorialCompleted, cancellationToken);

        if (!needsSeeding)
        {
            return false;
        }

        await using var transaction = earthDb.Database.CurrentTransaction is null
            ? await earthDb.Database.BeginTransactionAsync(cancellationToken)
            : null;

        var claimed = await earthDb.Profiles
            .Where(profile => profile.Id == profileId && !profile.TutorialSeeded && !profile.TutorialCompleted)
            .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.TutorialSeeded, true), cancellationToken);

        if (claimed is 0)
        {
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return false;
        }

        earthDb.Tokens.AddRange(CreateMilestoneATokens(profileId));
        await earthDb.SaveChangesAsync(cancellationToken);

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return true;
    }

    private static Rewards CreateRewards(int rubies = 0, int experiencePoints = 0, Dictionary<Guid, int>? items = null)
        => new(
            Rubies: rubies,
            ExperiencePoints: experiencePoints,
            Level: null,
            Items: items ?? [],
            Buildplates: [],
            Challenges: [],
            PersonaItems: []
        );
}
