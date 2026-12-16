using System.ComponentModel;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.ResourcePacks;
using Solace.Db.Playfab;
using Solace.Db.Playfab.Models.Items;
using Solace.Db.Playfab.Models.Tabs;
using Solace.StaticData;

namespace Solace.AuthServer.Utils;

internal static class DataSeedUtils
{
    public static async Task SeedPlayfabDataAsync(PlayfabDbContext playfabDb, Playfab staticData, bool update, bool force, TimeProvider timeProvider, CancellationToken cancellationToken = default)
    {
        var staticDataVersion = staticData.Version;

        await using var transaction = await playfabDb.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var seedHistory = await playfabDb.SeedingHistory.FirstOrDefaultAsync(history => history.Key == "PlayfabData", cancellationToken);

            var isFirstTime = seedHistory is null;
            var hasNewVersion = seedHistory is not null && staticData.Version > seedHistory.Version;

            var shouldSeed = force || isFirstTime || (update && hasNewVersion);

            if (!shouldSeed)
            {
                return;
            }

            // update should only touch default data
            if (isFirstTime || force)
            {
                await playfabDb.Tabs.ExecuteDeleteAsync(cancellationToken);
                await playfabDb.Items.ExecuteDeleteAsync(cancellationToken);
                await playfabDb.ItemData.ExecuteDeleteAsync(cancellationToken);
            }

            await InternalSeedPlayfabDataAsync(playfabDb, staticData, cancellationToken);

            var now = timeProvider.GetUtcNow();
            if (seedHistory is null)
            {
                seedHistory = new Db.Playfab.Models.SeedingHistory()
                {
                    Key = "PlayfabData",
                    SeededAt = now,
                    Version = staticDataVersion,
                };

                playfabDb.SeedingHistory.Add(seedHistory);
            }
            else
            {
                seedHistory.SeededAt = now;
                seedHistory.Version = staticDataVersion;
            }

            await playfabDb.SaveChangesAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static async Task InternalSeedPlayfabDataAsync(PlayfabDbContext playfabDb, Playfab staticData, CancellationToken cancellationToken)
    {
        foreach (var (itemId, item) in staticData.Items)
        {
            if (item.Data is Playfab.Item.QueryManifestData)
            {
                continue;
            }

            var itemEF = await playfabDb.Items
                .AsTracking()
                .Include(item => item.Data)
                .FirstOrDefaultAsync(item => item.Id == itemId, cancellationToken);

            if (itemEF is null)
            {
                itemEF = new ItemEF()
                {
                    Id = itemId,
                    Data = item.Data switch
                    {
                        Playfab.Item.BuildplateData => new BuildplateDataEF()
                        {
#pragma warning disable CS0618 // Type or member is obsolete
                            Id = itemId
#pragma warning restore CS0618 // Type or member is obsolete
                        },
                        Playfab.Item.InventoryItemData => new InventoryItemDataEF()
                        {
#pragma warning disable CS0618 // Type or member is obsolete
                            Id = itemId,
#pragma warning restore CS0618 // Type or member is obsolete
                        },
                        _ => throw new UnreachableException(),
                    }
                };

                itemEF.Data.Item = itemEF;

                playfabDb.Items.Add(itemEF);
            }
            else if (itemEF.Data is null || (itemEF.Data is BuildplateDataEF) != (item.Data is Playfab.Item.BuildplateData))
            {
                if (itemEF.Data is not null)
                {
                    playfabDb.ItemData.Remove(itemEF.Data);
                    await playfabDb.SaveChangesAsync(cancellationToken);
                }

                itemEF.Data = item.Data switch
                {
                    Playfab.Item.BuildplateData => new BuildplateDataEF()
                    {
#pragma warning disable CS0618 // Type or member is obsolete
                        Id = itemId
#pragma warning restore CS0618 // Type or member is obsolete
                    },
                    Playfab.Item.InventoryItemData => new InventoryItemDataEF()
                    {
#pragma warning disable CS0618 // Type or member is obsolete
                        Id = itemId,
#pragma warning restore CS0618 // Type or member is obsolete
                    },
                    _ => throw new UnreachableException(),
                };

                itemEF.Data.Item = itemEF;
            }

            itemEF.FriendlyId = item.FriendlyId;
            itemEF.Purchasable = item.Purchasable;
            itemEF.Title = item.Title;
            itemEF.Description = item.Description;
            itemEF.ThumbnailImageId = item.ThumbnailImageId;
            itemEF.CreationDate = new DateTimeOffset(item.CreationDate, TimeSpan.Zero);
            itemEF.LastModifiedDate = new DateTimeOffset(item.LastModifiedDate, TimeSpan.Zero);
            itemEF.StartDate = new DateTimeOffset(item.StartDate, TimeSpan.Zero);
            itemEF.SourceEntityId = item.SourceEntityId;
            itemEF.CreatorEntityId = item.CreatorEntityId;
            itemEF.Tags = [.. item.Tags];
            itemEF.Keywords = item.Keywords.ToDictionary(
                item => item.Key, item => new KeywordValuesEF()
                {
                    Values = [.. item.Value.Values],
                }, StringComparer.Ordinal);
            itemEF.TitleTranslations = item.TitleTranslations.ToDictionary(StringComparer.Ordinal);
            itemEF.DescriptionTranslations = item.DescriptionTranslations.ToDictionary(StringComparer.Ordinal);
            itemEF.ItemReferences = [.. item.ItemReferences.Select(itemRef =>
                new ItemReferenceEF(){
                    Id = itemRef.Id,
                    Amount = itemRef.Amount,
                })];

            switch (item.Data)
            {
                case Playfab.Item.BuildplateData buildplateData:
                    {
                        var data = (BuildplateDataEF)itemEF.Data!;

                        data.BuildplateId = buildplateData.Id;
                        data.Cost = buildplateData.Cost;
                        data.Size = buildplateData.Size switch
                        {
                            Playfab.Item.BuildplateSize.Small => BuildplateSizeEF.Small,
                            Playfab.Item.BuildplateSize.Medium => BuildplateSizeEF.Medium,
                            Playfab.Item.BuildplateSize.Large => BuildplateSizeEF.Large,
                            _ => throw new UnreachableException(),
                        };
                        data.UnlockLevel = buildplateData.UnlockLevel;
                        data.Rarity = ConvertRarity(buildplateData.Rarity);
                        data.Version = buildplateData.Version;
                    }

                    break;
                case Playfab.Item.InventoryItemData inventoryData:
                    {
                        var data = (InventoryItemDataEF)itemEF.Data!;

                        data.ItemId = inventoryData.Id;
                        data.Cost = inventoryData.Cost;
                        data.Amount = inventoryData.Amount;
                        data.Rarity = ConvertRarity(inventoryData.Rarity);
                        data.Version = inventoryData.Version;
                    }

                    break;
                default:
                    throw new NotImplementedException();
            }

            await playfabDb.SaveChangesAsync(cancellationToken);
        }

        for (var i = 0; i < staticData.StoreTabs.Length; i++)
        {
            var tab = staticData.StoreTabs[i];

            var tabEF = new TabEF()
            {
                TabIndex = i + 1,
                TabId = tab.TabId,
                TabTitle = tab.TabTitle,
                TabIcon = tab.TabIcon,
                ScreenLayoutQueries = [.. tab.ScreenLayoutQueries.Select(layoutQuery => new ScreenLayoutQueryEF()
                {
                    ColumnType = layoutQuery.ColumnType switch{
                        Playfab.Tab.ColumnType.Rectangle => ColumnTypeEF.Rectangle,
                        Playfab.Tab.ColumnType.Square => ColumnTypeEF.Square,
                        Playfab.Tab.ColumnType.Grid => ColumnTypeEF.Grid,
                        _ => throw new UnreachableException(),
                    },
                    ComponentId = layoutQuery.ComponentId,
                    Queries = [.. layoutQuery.Queries.Select(query => new QueryEF() {
                        TopCount = query.TopCount,
                        ProductIds = [..query.ProductIds.Select(Guid.Parse)],
                        QueryContentTypes = [..query.QueryContentTypes.Select(contentType => contentType switch
                        {
                            Playfab.ContentType.Durable => ContentTypeEF.Durable,
                            Playfab.ContentType.Collection => ContentTypeEF.Collection,
                            Playfab.ContentType.Bundle => ContentTypeEF.Bundle,
                            Playfab.ContentType.Persona => ContentTypeEF.Persona,
                            Playfab.ContentType.Genoa => ContentTypeEF.Genoa,
                            Playfab.ContentType.BuildplateOffer => ContentTypeEF.BuildplateOffer,
                            Playfab.ContentType.RubyOffer => ContentTypeEF.RubyOffer,
                            Playfab.ContentType.InventoryItemOffer => ContentTypeEF.InventoryItemOffer,
                            _ => throw new UnreachableException(),
                        })]
                    })],
                })],
            };

            playfabDb.Tabs.Add(tabEF);

            await playfabDb.SaveChangesAsync(cancellationToken);
        }

        static RarityEF ConvertRarity(Playfab.Item.Rarity rarity)
        {
            return rarity switch
            {
                Playfab.Item.Rarity.None => RarityEF.None,
                Playfab.Item.Rarity.Common => RarityEF.Common,
                Playfab.Item.Rarity.Uncommon => RarityEF.Uncommon,
                Playfab.Item.Rarity.Rare => RarityEF.Rare,
                Playfab.Item.Rarity.Epic => RarityEF.Epic,
                Playfab.Item.Rarity.Legendary => RarityEF.Legendary,
                _ => throw new UnreachableException(),
            };
        }
    }

    public const string ChallengesDataSeedKey = "ChallengesData";

    public static async Task SeedChallengesDataAsync(EarthDbContext earthDb, ChallengesCatalog staticData, Catalog catalog, bool update, bool force, TimeProvider timeProvider, CancellationToken cancellationToken = default)
    {
        var staticVersion = staticData.Version;
        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var seedHistory = await earthDb.SeedingHistory.FirstOrDefaultAsync(history => history.Key == ChallengesDataSeedKey, cancellationToken);
            var isFirstTime = seedHistory is null;
            var hasNewVersion = seedHistory is not null && staticVersion > seedHistory.Version;

            if (!force && !isFirstTime && (!update || !hasNewVersion))
            {
                return;
            }

            if (isFirstTime || force)
            {
                await earthDb.Challenges.ExecuteDeleteAsync(cancellationToken);
                await earthDb.Seasons.ExecuteDeleteAsync(cancellationToken);
                await earthDb.ResourcePackAssets.ExecuteDeleteAsync(cancellationToken);
                await earthDb.ResourcePackTranslations.ExecuteDeleteAsync(cancellationToken);
            }

            foreach (var (_, staticSeason) in staticData.Seasons)
            {
                var seasonEF = await earthDb.Seasons.Include(season => season.Challenges).FirstOrDefaultAsync(season => season.Id == staticSeason.Id, cancellationToken);
                if (seasonEF is null)
                {
                    seasonEF = new SeasonEF
                    {
                        Id = staticSeason.Id,
                        SeasonNumber = staticSeason.SeasonNumber,
                        StartDate = null,
                        EndDate = null,
                        IsActive = false,
                        ExclusiveRewards = staticSeason.ExclusiveRewards is not null ? ConvertRewards(staticSeason.ExclusiveRewards) : null,
                    };

                    earthDb.Seasons.Add(seasonEF);
                }
                else
                {
                    seasonEF.ExclusiveRewards = staticSeason.ExclusiveRewards is not null ? ConvertRewards(staticSeason.ExclusiveRewards) : null;
                }

                foreach (var staticChallenge in staticSeason.Challenges)
                {
                    var challengeEF = seasonEF.Challenges.FirstOrDefault(challenge => challenge.Id == staticChallenge.Id);
                    var rewards = ConvertRewards(staticChallenge.Rewards);

                    if (challengeEF is null)
                    {
                        challengeEF = new ChallengeDefinitionEF
                        {
                            Id = staticChallenge.Id,
                            SeasonId = seasonEF.Id,
                            Category = ChallengeCategoryEF.Season,
                            Duration = ChallengeDurationEF.Season,
                            Type = ChallengeTypeEF.Regular,
                            CategoryKey = null,
                            IsEnabled = true,
                            ParentId = staticChallenge.ParentId,
                            PrerequisiteIds = [.. staticChallenge.PrerequisiteIds],
                            PrerequisiteLogicalCondition = MapLogicalCondition(staticChallenge.PrerequisiteLogicalCondition),
                            Order = staticChallenge.Order,
                            TotalThreshold = staticChallenge.TotalThreshold,
                            ObjectiveType = MapObjectiveType(staticChallenge.ObjectiveType),
                            ObjectiveTarget = staticChallenge.ObjectiveTarget,
                            IsFinalSeasonChallenge = staticChallenge.IsFinalSeasonChallenge,
                            Rewards = rewards,
                        };

                        earthDb.Challenges.Add(challengeEF);
                    }
                    else
                    {
                        challengeEF.Category = ChallengeCategoryEF.Season;
                        challengeEF.Duration = ChallengeDurationEF.Season;
                        challengeEF.Type = ChallengeTypeEF.Regular;
                        challengeEF.CategoryKey = null;
                        challengeEF.IsEnabled = true;
                        challengeEF.ParentId = staticChallenge.ParentId;
                        challengeEF.PrerequisiteIds = [.. staticChallenge.PrerequisiteIds];
                        challengeEF.PrerequisiteLogicalCondition = MapLogicalCondition(staticChallenge.PrerequisiteLogicalCondition);
                        challengeEF.Order = staticChallenge.Order;
                        challengeEF.TotalThreshold = staticChallenge.TotalThreshold;
                        challengeEF.ObjectiveType = MapObjectiveType(staticChallenge.ObjectiveType);
                        challengeEF.ObjectiveTarget = staticChallenge.ObjectiveTarget;
                        challengeEF.IsFinalSeasonChallenge = staticChallenge.IsFinalSeasonChallenge;
                        challengeEF.Rewards = rewards;
                    }
                }

                foreach (var (resourcePackPath, diskFilePath) in staticSeason.TextureFiles)
                {
                    var assetBytes = await File.ReadAllBytesAsync(diskFilePath, cancellationToken);
                    var existingAsset = await earthDb.ResourcePackAssets.FirstOrDefaultAsync(asset => asset.Path == resourcePackPath, cancellationToken);
                    if (existingAsset is null)
                    {
                        earthDb.ResourcePackAssets.Add(new ResourcePackAssetEF
                        {
                            Path = resourcePackPath,
                            Data = assetBytes,
                        });
                    }
                    else
                    {
                        existingAsset.Data = assetBytes;
                    }
                }

                await UpsertTranslationsAsync(earthDb, staticSeason.GetAllTranslations(), cancellationToken);
            }

            foreach (var (_, staticJournalChallenge) in staticData.JournalChallenges)
            {
                var challengeEF = await earthDb.Challenges.FirstOrDefaultAsync(challenge => challenge.Id == staticJournalChallenge.Id, cancellationToken);
                var rewards = ConvertRewards(staticJournalChallenge.Rewards);
                var groupId = catalog.ItemJournalGroupsCatalog.GetGroupId(staticJournalChallenge.Category);

                if (challengeEF is null)
                {
                    challengeEF = new ChallengeDefinitionEF
                    {
                        Id = staticJournalChallenge.Id,
                        SeasonId = null,
                        Category = ChallengeCategoryEF.Journal,
                        Duration = ChallengeDurationEF.Career,
                        Type = ChallengeTypeEF.Journal,
                        CategoryKey = staticJournalChallenge.Category,
                        IsEnabled = true,
                        ParentId = null,
                        PrerequisiteIds = [],
                        PrerequisiteLogicalCondition = LogicalConditionEF.And,
                        Order = staticJournalChallenge.Order,
                        TotalThreshold = staticJournalChallenge.TotalThreshold,
                        ObjectiveType = ObjectiveTypeEF.JournalItemUnlocked,
                        ObjectiveTarget = groupId,
                        IsFinalSeasonChallenge = false,
                        Rewards = rewards,
                    };

                    earthDb.Challenges.Add(challengeEF);
                }
                else
                {
                    challengeEF.SeasonId = null;
                    challengeEF.Category = ChallengeCategoryEF.Journal;
                    challengeEF.Duration = ChallengeDurationEF.Career;
                    challengeEF.Type = ChallengeTypeEF.Journal;
                    challengeEF.CategoryKey = staticJournalChallenge.Category;
                    challengeEF.IsEnabled = true;
                    challengeEF.ParentId = null;
                    challengeEF.PrerequisiteIds = [];
                    challengeEF.PrerequisiteLogicalCondition = LogicalConditionEF.And;
                    challengeEF.Order = staticJournalChallenge.Order;
                    challengeEF.TotalThreshold = staticJournalChallenge.TotalThreshold;
                    challengeEF.ObjectiveType = ObjectiveTypeEF.JournalItemUnlocked;
                    challengeEF.ObjectiveTarget = groupId;
                    challengeEF.IsFinalSeasonChallenge = false;
                    challengeEF.Rewards = rewards;
                }

                await UpsertTranslationsAsync(earthDb, staticJournalChallenge.GetAllTranslations(), cancellationToken);
            }

            foreach (var (_, staticDailyChallenge) in staticData.DailyChallenges)
            {
                var challengeEF = await earthDb.Challenges.FirstOrDefaultAsync(challenge => challenge.Id == staticDailyChallenge.Id, cancellationToken);
                var rewards = ConvertRewards(staticDailyChallenge.Rewards);

                if (challengeEF is null)
                {
                    challengeEF = new ChallengeDefinitionEF
                    {
                        Id = staticDailyChallenge.Id,
                        SeasonId = null,
                        Category = ChallengeCategoryEF.Daily,
                        Duration = ChallengeDurationEF.PersonalTimed,
                        Type = ChallengeTypeEF.Regular,
                        CategoryKey = staticDailyChallenge.Category,
                        Rarity = null,
                        Weight = staticDailyChallenge.Weight,
                        IsEnabled = true,
                        ParentId = null,
                        PrerequisiteIds = [],
                        PrerequisiteLogicalCondition = LogicalConditionEF.And,
                        Order = 0,
                        TotalThreshold = staticDailyChallenge.TotalThreshold,
                        ObjectiveType = MapObjectiveType(staticDailyChallenge.ObjectiveType),
                        ObjectiveTarget = staticDailyChallenge.ObjectiveTarget,
                        ObjectiveMetadata = staticDailyChallenge.ObjectiveMetadata,
                        IsFinalSeasonChallenge = false,
                        Rewards = rewards,
                    };

                    earthDb.Challenges.Add(challengeEF);
                }
                else
                {
                    challengeEF.SeasonId = null;
                    challengeEF.Category = ChallengeCategoryEF.Daily;
                    challengeEF.Duration = ChallengeDurationEF.PersonalTimed;
                    challengeEF.Type = ChallengeTypeEF.Regular;
                    challengeEF.CategoryKey = staticDailyChallenge.Category;
                    challengeEF.Rarity = null;
                    challengeEF.Weight = staticDailyChallenge.Weight;
                    challengeEF.IsEnabled = true;
                    challengeEF.ParentId = null;
                    challengeEF.PrerequisiteIds = [];
                    challengeEF.PrerequisiteLogicalCondition = LogicalConditionEF.And;
                    challengeEF.Order = 0;
                    challengeEF.TotalThreshold = staticDailyChallenge.TotalThreshold;
                    challengeEF.ObjectiveType = MapObjectiveType(staticDailyChallenge.ObjectiveType);
                    challengeEF.ObjectiveTarget = staticDailyChallenge.ObjectiveTarget;
                    challengeEF.ObjectiveMetadata = staticDailyChallenge.ObjectiveMetadata;
                    challengeEF.IsFinalSeasonChallenge = false;
                    challengeEF.Rewards = rewards;
                }

                await UpsertTranslationsAsync(earthDb, staticDailyChallenge.GetAllTranslations(), cancellationToken);
            }

            foreach (var (_, staticTappableChallenge) in staticData.TappableChallenges)
            {
                var challengeEF = await earthDb.Challenges.FirstOrDefaultAsync(challenge => challenge.Id == staticTappableChallenge.Id, cancellationToken);
                var rewards = ConvertRewards(staticTappableChallenge.Rewards);

                if (challengeEF is null)
                {
                    challengeEF = new ChallengeDefinitionEF
                    {
                        Id = staticTappableChallenge.Id,
                        SeasonId = null,
                        Category = ChallengeCategoryEF.Activity,
                        Duration = ChallengeDurationEF.PersonalContinuous,
                        Type = ChallengeTypeEF.Regular,
                        CategoryKey = staticTappableChallenge.Category,
                        Rarity = MapChallengeRarity(staticTappableChallenge.Rarity),
                        Weight = staticTappableChallenge.Weight,
                        IsEnabled = true,
                        ParentId = null,
                        PrerequisiteIds = [],
                        PrerequisiteLogicalCondition = LogicalConditionEF.And,
                        Order = 0,
                        TotalThreshold = staticTappableChallenge.TotalThreshold,
                        ObjectiveType = MapObjectiveType(staticTappableChallenge.ObjectiveType),
                        ObjectiveTarget = staticTappableChallenge.ObjectiveTarget,
                        ObjectiveMetadata = staticTappableChallenge.ObjectiveMetadata,
                        IsFinalSeasonChallenge = false,
                        Rewards = rewards,
                    };

                    earthDb.Challenges.Add(challengeEF);
                }
                else
                {
                    challengeEF.SeasonId = null;
                    challengeEF.Category = ChallengeCategoryEF.Activity;
                    challengeEF.Duration = ChallengeDurationEF.PersonalContinuous;
                    challengeEF.Type = ChallengeTypeEF.Regular;
                    challengeEF.CategoryKey = staticTappableChallenge.Category;
                    challengeEF.Rarity = MapChallengeRarity(staticTappableChallenge.Rarity);
                    challengeEF.Weight = staticTappableChallenge.Weight;
                    challengeEF.IsEnabled = true;
                    challengeEF.ParentId = null;
                    challengeEF.PrerequisiteIds = [];
                    challengeEF.PrerequisiteLogicalCondition = LogicalConditionEF.And;
                    challengeEF.Order = 0;
                    challengeEF.TotalThreshold = staticTappableChallenge.TotalThreshold;
                    challengeEF.ObjectiveType = MapObjectiveType(staticTappableChallenge.ObjectiveType);
                    challengeEF.ObjectiveTarget = staticTappableChallenge.ObjectiveTarget;
                    challengeEF.ObjectiveMetadata = staticTappableChallenge.ObjectiveMetadata;
                    challengeEF.IsFinalSeasonChallenge = false;
                    challengeEF.Rewards = rewards;
                }

                await UpsertTranslationsAsync(earthDb, staticTappableChallenge.GetAllTranslations(), cancellationToken);
            }

            foreach (var (_, staticDailyLoginChallenge) in staticData.DailyLoginChallenges)
            {
                var challengeEF = await earthDb.Challenges.FirstOrDefaultAsync(challenge => challenge.Id == staticDailyLoginChallenge.Id, cancellationToken);
                var rewards = ConvertRewards(staticDailyLoginChallenge.Rewards);

                if (challengeEF is null)
                {
                    challengeEF = new ChallengeDefinitionEF
                    {
                        Id = staticDailyLoginChallenge.Id,
                        SeasonId = null,
                        Category = ChallengeCategoryEF.Daily,
                        Duration = ChallengeDurationEF.SignIn,
                        Type = ChallengeTypeEF.Regular,
                        CategoryKey = "daily_login",
                        Rarity = null,
                        Weight = 1,
                        IsEnabled = true,
                        ParentId = staticDailyLoginChallenge.ParentId,
                        PrerequisiteIds = [.. staticDailyLoginChallenge.PrerequisiteIds],
                        PrerequisiteLogicalCondition = LogicalConditionEF.And,
                        Order = staticDailyLoginChallenge.Order,
                        TotalThreshold = staticDailyLoginChallenge.TotalThreshold,
                        ObjectiveType = ObjectiveTypeEF.SignIn,
                        ObjectiveTarget = null,
                        ObjectiveMetadata = null,
                        IsFinalSeasonChallenge = false,
                        Rewards = rewards,
                    };

                    earthDb.Challenges.Add(challengeEF);
                }
                else
                {
                    challengeEF.SeasonId = null;
                    challengeEF.Category = ChallengeCategoryEF.Daily;
                    challengeEF.Duration = ChallengeDurationEF.SignIn;
                    challengeEF.Type = ChallengeTypeEF.Regular;
                    challengeEF.CategoryKey = "daily_login";
                    challengeEF.Rarity = null;
                    challengeEF.Weight = 1;
                    challengeEF.IsEnabled = true;
                    challengeEF.ParentId = staticDailyLoginChallenge.ParentId;
                    challengeEF.PrerequisiteIds = [.. staticDailyLoginChallenge.PrerequisiteIds];
                    challengeEF.PrerequisiteLogicalCondition = LogicalConditionEF.And;
                    challengeEF.Order = staticDailyLoginChallenge.Order;
                    challengeEF.TotalThreshold = staticDailyLoginChallenge.TotalThreshold;
                    challengeEF.ObjectiveType = ObjectiveTypeEF.SignIn;
                    challengeEF.ObjectiveTarget = null;
                    challengeEF.ObjectiveMetadata = null;
                    challengeEF.IsFinalSeasonChallenge = false;
                    challengeEF.Rewards = rewards;
                }

                await UpsertTranslationsAsync(earthDb, staticDailyLoginChallenge.GetAllTranslations(), cancellationToken);
            }

            var now = timeProvider.GetUtcNow();
            if (seedHistory is null)
            {
                earthDb.SeedingHistory.Add(new Db.Earth.Models.SeedingHistory
                {
                    Key = ChallengesDataSeedKey,
                    SeededAt = now,
                    Version = staticVersion,
                });
            }
            else
            {
                seedHistory.SeededAt = now;
                seedHistory.Version = staticVersion;
            }

            await earthDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        static async Task UpsertTranslationsAsync(EarthDbContext db, IEnumerable<(string Language, string Key, string Value)> translations, CancellationToken cancellationToken)
        {
            foreach (var (language, key, value) in translations)
            {
                var existingTranslation = await db.ResourcePackTranslations.FirstOrDefaultAsync(translation => translation.Language == language && translation.Key == key, cancellationToken);
                if (existingTranslation is null)
                {
                    db.ResourcePackTranslations.Add(new ResourcePackTranslationEF
                    {
                        Language = language,
                        Key = key,
                        Value = value,
                    });
                }
                else
                {
                    existingTranslation.Value = value;
                }
            }
        }

        static Db.Earth.Models.Common.Rewards ConvertRewards(ChallengesCatalog.Rewards rewards)
        {
            var items = new Dictionary<Guid, int>();
            foreach (var item in rewards.Inventory)
            {
                items[item.Id] = items.GetValueOrDefault(item.Id, 0) + item.Amount;
            }

            return new Db.Earth.Models.Common.Rewards(
                rewards.Rubies ?? 0,
                rewards.ExperiencePoints ?? 0,
                rewards.Level,
                items,
                [.. rewards.Buildplates],
                [.. rewards.Challenges.Select(challenge => new Db.Earth.Models.Common.RewardChallengeEntry(challenge.Id, Db.Earth.Models.Common.RarityEF.Common))],
                [.. rewards.PersonaItems]
            );
        }

        static LogicalConditionEF MapLogicalCondition(LogicalCondition condition)
        {
            return condition switch
            {
                LogicalCondition.And => LogicalConditionEF.And,
                LogicalCondition.Or => LogicalConditionEF.Or,
                _ => throw new InvalidEnumArgumentException(nameof(condition), (int)condition, typeof(LogicalCondition)),
            };
        }

        static Db.Earth.Models.Common.RarityEF MapChallengeRarity(ChallengeRarity rarity)
        {
            return rarity switch
            {
                ChallengeRarity.Common => Db.Earth.Models.Common.RarityEF.Common,
                ChallengeRarity.Uncommon => Db.Earth.Models.Common.RarityEF.Uncommon,
                ChallengeRarity.Rare => Db.Earth.Models.Common.RarityEF.Rare,
                ChallengeRarity.Epic => Db.Earth.Models.Common.RarityEF.Epic,
                ChallengeRarity.Legendary => Db.Earth.Models.Common.RarityEF.Legendary,
                _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(ChallengeRarity)),
            };
        }

        static ObjectiveTypeEF MapObjectiveType(ObjectiveType type)
        {
            return type switch
            {
                ObjectiveType.TappableCollected => ObjectiveTypeEF.TappableCollected,
                ObjectiveType.CraftItem => ObjectiveTypeEF.CraftItem,
                ObjectiveType.SmeltItem => ObjectiveTypeEF.SmeltItem,
                ObjectiveType.AdventurePlayed => ObjectiveTypeEF.AdventurePlayed,
                ObjectiveType.DefeatMob => ObjectiveTypeEF.DefeatMob,
                ObjectiveType.SeasonCapstone => ObjectiveTypeEF.SeasonCapstone,
                ObjectiveType.PlaceBlock => ObjectiveTypeEF.PlaceBlock,
                ObjectiveType.JournalItemUnlocked => ObjectiveTypeEF.JournalItemUnlocked,
                ObjectiveType.CollectItem => ObjectiveTypeEF.CollectItem,
                ObjectiveType.UseBoost => ObjectiveTypeEF.UseBoost,
                ObjectiveType.SignIn => ObjectiveTypeEF.SignIn,
                _ => throw new InvalidEnumArgumentException(nameof(type), (int)type, typeof(ObjectiveType)),
            };
        }
    }
}
