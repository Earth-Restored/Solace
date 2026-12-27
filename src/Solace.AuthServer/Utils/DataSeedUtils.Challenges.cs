using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.ResourcePacks;
using Solace.StaticData;

namespace Solace.AuthServer.Utils;

internal static partial class DataSeedUtils
{
    public static async Task<SeedResult> SeedChallengesDataAsync(EarthDbContext earthDb, ChallengesCatalog staticData, Catalog catalog, bool update, bool force, TimeProvider timeProvider, CancellationToken cancellationToken = default)
    {
        var staticVersion = staticData.Version;
        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var seedHistory = await earthDb.SeedingHistory
                .AsTracking()
                .FirstOrDefaultAsync(history => history.Key == ChallengesDataSeedKey, cancellationToken);

            var isFirstTime = seedHistory is null;
            var hasNewVersion = seedHistory is not null && staticVersion > seedHistory.Version;
            var hasSeededEntities = !isFirstTime && await earthDb.SeededEntities
                .AnyAsync(entity => EarthChallengeEntityTypes.Contains(entity.EntityType), cancellationToken);
            var needsBackfill = !isFirstTime && !force && !hasSeededEntities && !hasNewVersion;

            var shouldSeed = force || isFirstTime || (update && hasNewVersion) || needsBackfill;
            if (!shouldSeed)
            {
                return default;
            }

            if (isFirstTime || force)
            {
                await earthDb.Challenges.ExecuteDeleteAsync(cancellationToken);
                await earthDb.Seasons.ExecuteDeleteAsync(cancellationToken);
                await earthDb.ResourcePackAssets.ExecuteDeleteAsync(cancellationToken);
                await earthDb.ResourcePackTranslations.ExecuteDeleteAsync(cancellationToken);
                await earthDb.SeededEntities
                    .Where(entity => EarthChallengeEntityTypes.Contains(entity.EntityType))
                    .ExecuteDeleteAsync(cancellationToken);

                var (inserted, _, _, _, _) = await SyncChallengesDataAsync(
                    earthDb,
                    staticData,
                    catalog,
                    bootstrapUpdateExisting: true,
                    backfillOnly: false,
                    cancellationToken);

                UpsertEarthSeedHistory(earthDb, seedHistory, staticVersion, timeProvider.GetUtcNow());
                await earthDb.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new SeedResult(Changed: true, Inserted: inserted, Updated: 0, Removed: 0, SkippedModified: 0, SkippedDeleted: 0);
            }

            if (needsBackfill)
            {
                await SyncChallengesDataAsync(
                    earthDb,
                    staticData,
                    catalog,
                    bootstrapUpdateExisting: false,
                    backfillOnly: true,
                    cancellationToken);

                await earthDb.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return default;
            }

            var bootstrapUpdateExisting = !hasSeededEntities;
            var result = await SyncChallengesDataAsync(
                earthDb,
                staticData,
                catalog,
                bootstrapUpdateExisting: bootstrapUpdateExisting,
                backfillOnly: false,
                cancellationToken);

            UpsertEarthSeedHistory(earthDb, seedHistory, staticVersion, timeProvider.GetUtcNow());
            await earthDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var changed = result.Inserted > 0 || result.Updated > 0 || result.Removed > 0;
            return new SeedResult(changed, result.Inserted, result.Updated, result.Removed, result.SkippedModified, result.SkippedDeleted);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static void UpsertEarthSeedHistory(EarthDbContext earthDb, Db.Earth.Models.SeedingHistory? seedHistory, Version version, DateTimeOffset now)
    {
        if (seedHistory is null)
        {
            earthDb.SeedingHistory.Add(new Db.Earth.Models.SeedingHistory
            {
                Key = ChallengesDataSeedKey,
                SeededAt = now,
                Version = version,
            });
        }
        else
        {
            seedHistory.SeededAt = now;
            seedHistory.Version = version;
        }
    }

    private static async Task<(int Inserted, int Updated, int Removed, int SkippedModified, int SkippedDeleted)> SyncChallengesDataAsync(EarthDbContext earthDb, ChallengesCatalog staticData, Catalog catalog, bool bootstrapUpdateExisting, bool backfillOnly, CancellationToken cancellationToken)
    {
        var inserted = 0;
        var updated = 0;
        var removed = 0;
        var skippedModified = 0;
        var skippedDeleted = 0;

        var seededRows = await earthDb.SeededEntities
            .AsTracking()
            .Where(entity => EarthChallengeEntityTypes.Contains(entity.EntityType))
            .ToListAsync(cancellationToken);
        var seededMap = seededRows.ToDictionary(row => (row.EntityType, row.EntityKey));

        var existingSeasons = (await earthDb.Seasons
            .AsTracking()
            .ToListAsync(cancellationToken))
            .ToDictionary(season => season.Id);
        var usedSeasonNumbers = existingSeasons.Values.Select(season => season.SeasonNumber).ToHashSet();

        var existingChallenges = (await earthDb.Challenges
            .AsTracking()
            .ToListAsync(cancellationToken))
            .ToDictionary(challenge => challenge.Id);

        var existingAssets = (await earthDb.ResourcePackAssets
            .AsTracking()
            .ToListAsync(cancellationToken))
            .ToDictionary(asset => asset.Path, StringComparer.Ordinal);

        var existingTranslations = (await earthDb.ResourcePackTranslations
            .AsTracking()
            .ToListAsync(cancellationToken))
            .ToDictionary(translation => (translation.Language, translation.Key));

        var seenKeys = new HashSet<(string EntityType, string EntityKey)>();
        var desiredTranslations = new Dictionary<(string Language, string Key), string>();
        var desiredAssets = new Dictionary<string, string>(StringComparer.Ordinal);
        var desiredChallenges = new List<ChallengeDefinitionEF>();

        // sync seasons
        foreach (var (_, staticSeason) in staticData.Seasons)
        {
            var seasonKey = staticSeason.Id.ToString("D");
            seenKeys.Add((EarthSeasonEntityType, seasonKey));

            var desiredRewards = staticSeason.ExclusiveRewards is not null
                ? ConvertRewards(staticSeason.ExclusiveRewards)
                : null;
            var desiredSeason = new SeasonEF
            {
                Id = staticSeason.Id,
                SeasonNumber = staticSeason.SeasonNumber,
                StartDate = null,
                EndDate = null,
                IsActive = false,
                ExclusiveRewards = desiredRewards,
            };
            var desiredHash = ComputeSeasonHash(desiredSeason);

            existingSeasons.TryGetValue(staticSeason.Id, out var existingSeason);
            seededMap.TryGetValue((EarthSeasonEntityType, seasonKey), out var tracked);

            var seasonAvailable = existingSeason is not null;

            if (backfillOnly)
            {
                var hashToRecord = existingSeason is null
                    ? desiredHash
                    : ComputeSeasonHash(existingSeason) == desiredHash
                        ? desiredHash
                        : UserModifiedSentinel;

                RecordEarthSeededEntity(earthDb, seededMap, EarthSeasonEntityType, seasonKey, hashToRecord);
            }
            else if (tracked is null)
            {
                if (existingSeason is null)
                {
                    if (usedSeasonNumbers.Contains(staticSeason.SeasonNumber))
                    {
                        // user already has a custom season with this SeasonNumber
                        skippedModified++;
                    }
                    else
                    {
                        earthDb.Seasons.Add(desiredSeason);
                        existingSeasons[staticSeason.Id] = desiredSeason;
                        usedSeasonNumbers.Add(staticSeason.SeasonNumber);
                        RecordEarthSeededEntity(earthDb, seededMap, EarthSeasonEntityType, seasonKey, desiredHash);
                        inserted++;
                        seasonAvailable = true;
                    }
                }
                else if (bootstrapUpdateExisting)
                {
                    var currentHash = ComputeSeasonHash(existingSeason);
                    if (currentHash != desiredHash)
                    {
                        existingSeason.ExclusiveRewards = desiredRewards;
                        updated++;
                    }

                    RecordEarthSeededEntity(earthDb, seededMap, EarthSeasonEntityType, seasonKey, desiredHash);
                }
                else
                {
                    var currentHash = ComputeSeasonHash(existingSeason);
                    if (currentHash == desiredHash)
                    {
                        RecordEarthSeededEntity(earthDb, seededMap, EarthSeasonEntityType, seasonKey, desiredHash);
                    }
                    else
                    {
                        RecordEarthSeededEntity(earthDb, seededMap, EarthSeasonEntityType, seasonKey, UserModifiedSentinel);
                        skippedModified++;
                    }
                }
            }
            else if (existingSeason is null)
            {
                skippedDeleted++;
            }
            else
            {
                var currentHash = ComputeSeasonHash(existingSeason);
                if (currentHash != tracked.ContentHash)
                {
                    skippedModified++;
                }
                else if (desiredHash != tracked.ContentHash)
                {
                    existingSeason.ExclusiveRewards = desiredRewards;
                    tracked.ContentHash = desiredHash;
                    updated++;
                }
            }

            // only seed season challenges if the season exists
            if (seasonAvailable || backfillOnly)
            {
                foreach (var staticChallenge in staticSeason.Challenges)
                {
                    desiredChallenges.Add(new ChallengeDefinitionEF
                    {
                        Id = staticChallenge.Id,
                        SeasonId = staticSeason.Id,
                        Category = ChallengeCategoryEF.Season,
                        Duration = ChallengeDurationEF.Season,
                        Type = ChallengeTypeEF.Regular,
                        CategoryKey = null,
                        Rarity = null,
                        Weight = 1,
                        IsEnabled = true,
                        ParentId = staticChallenge.ParentId,
                        PrerequisiteIds = [.. staticChallenge.PrerequisiteIds],
                        PrerequisiteLogicalCondition = MapLogicalCondition(staticChallenge.PrerequisiteLogicalCondition),
                        Order = staticChallenge.Order,
                        TotalThreshold = staticChallenge.TotalThreshold,
                        ObjectiveType = MapObjectiveType(staticChallenge.ObjectiveType),
                        ObjectiveTarget = staticChallenge.ObjectiveTarget,
                        ObjectiveMetadata = null,
                        IsFinalSeasonChallenge = staticChallenge.IsFinalSeasonChallenge,
                        Rewards = ConvertRewards(staticChallenge.Rewards),
                    });
                }

                foreach (var (resourcePackPath, diskFilePath) in staticSeason.TextureFiles)
                {
                    desiredAssets[resourcePackPath] = diskFilePath;
                }

                foreach (var (language, key, value) in staticSeason.GetAllTranslations())
                {
                    desiredTranslations[(language, key)] = value;
                }
            }
        }

        // collect non-season challenges & translations
        foreach (var (_, staticJournalChallenge) in staticData.JournalChallenges)
        {
            var groupId = catalog.ItemJournalGroupsCatalog.GetGroupId(staticJournalChallenge.Category);
            desiredChallenges.Add(new ChallengeDefinitionEF
            {
                Id = staticJournalChallenge.Id,
                SeasonId = null,
                Category = ChallengeCategoryEF.Journal,
                Duration = ChallengeDurationEF.Career,
                Type = ChallengeTypeEF.Journal,
                CategoryKey = staticJournalChallenge.Category,
                Rarity = null,
                Weight = 1,
                IsEnabled = true,
                ParentId = null,
                PrerequisiteIds = [],
                PrerequisiteLogicalCondition = LogicalConditionEF.And,
                Order = staticJournalChallenge.Order,
                TotalThreshold = staticJournalChallenge.TotalThreshold,
                ObjectiveType = ObjectiveTypeEF.JournalItemUnlocked,
                ObjectiveTarget = groupId,
                ObjectiveMetadata = null,
                IsFinalSeasonChallenge = false,
                Rewards = ConvertRewards(staticJournalChallenge.Rewards),
            });

            foreach (var (language, key, value) in staticJournalChallenge.GetAllTranslations())
            {
                desiredTranslations[(language, key)] = value;
            }
        }

        foreach (var (_, staticDailyChallenge) in staticData.DailyChallenges)
        {
            desiredChallenges.Add(new ChallengeDefinitionEF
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
                Rewards = ConvertRewards(staticDailyChallenge.Rewards),
            });

            foreach (var (language, key, value) in staticDailyChallenge.GetAllTranslations())
            {
                desiredTranslations[(language, key)] = value;
            }
        }

        foreach (var (_, staticTappableChallenge) in staticData.TappableChallenges)
        {
            desiredChallenges.Add(new ChallengeDefinitionEF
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
                Rewards = ConvertRewards(staticTappableChallenge.Rewards),
            });

            foreach (var (language, key, value) in staticTappableChallenge.GetAllTranslations())
            {
                desiredTranslations[(language, key)] = value;
            }
        }

        foreach (var (_, staticDailyLoginChallenge) in staticData.DailyLoginChallenges)
        {
            desiredChallenges.Add(new ChallengeDefinitionEF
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
                Rewards = ConvertRewards(staticDailyLoginChallenge.Rewards),
            });

            foreach (var (language, key, value) in staticDailyLoginChallenge.GetAllTranslations())
            {
                desiredTranslations[(language, key)] = value;
            }
        }

        foreach (var (_, staticOobeChallenge) in staticData.OobeChallenges)
        {
            desiredChallenges.Add(new ChallengeDefinitionEF
            {
                Id = staticOobeChallenge.Id,
                SeasonId = null,
                Category = ChallengeCategoryEF.Activity,
                Duration = ChallengeDurationEF.OOBE,
                Type = ChallengeTypeEF.Regular,
                CategoryKey = "activity",
                Rarity = null,
                Weight = 1,
                IsEnabled = true,
                ParentId = null,
                PrerequisiteIds = [],
                PrerequisiteLogicalCondition = LogicalConditionEF.And,
                Order = staticOobeChallenge.Order,
                TotalThreshold = staticOobeChallenge.TotalThreshold,
                ObjectiveType = MapObjectiveType(staticOobeChallenge.ObjectiveType),
                ObjectiveTarget = staticOobeChallenge.ObjectiveTarget,
                ObjectiveMetadata = staticOobeChallenge.ObjectiveMetadata,
                IsFinalSeasonChallenge = false,
                Rewards = ConvertRewards(staticOobeChallenge.Rewards),
            });

            foreach (var (language, key, value) in staticOobeChallenge.GetAllTranslations())
            {
                desiredTranslations[(language, key)] = value;
            }
        }

        // sync challenges
        foreach (var desiredChallenge in desiredChallenges)
        {
            var challengeKey = desiredChallenge.Id.ToString("D");
            seenKeys.Add((EarthChallengeEntityType, challengeKey));

            var desiredHash = ComputeChallengeHash(desiredChallenge);

            existingChallenges.TryGetValue(desiredChallenge.Id, out var existingChallenge);
            seededMap.TryGetValue((EarthChallengeEntityType, challengeKey), out var tracked);

            if (backfillOnly)
            {
                var hashToRecord = existingChallenge is null
                    ? desiredHash
                    : ComputeChallengeHash(existingChallenge) == desiredHash
                        ? desiredHash
                        : UserModifiedSentinel;

                RecordEarthSeededEntity(earthDb, seededMap, EarthChallengeEntityType, challengeKey, hashToRecord);
                continue;
            }

            if (tracked is null)
            {
                if (existingChallenge is null)
                {
                    earthDb.Challenges.Add(desiredChallenge);
                    existingChallenges[desiredChallenge.Id] = desiredChallenge;
                    RecordEarthSeededEntity(earthDb, seededMap, EarthChallengeEntityType, challengeKey, desiredHash);
                    inserted++;
                }
                else if (bootstrapUpdateExisting)
                {
                    var currentHash = ComputeChallengeHash(existingChallenge);
                    if (currentHash != desiredHash)
                    {
                        ApplyChallenge(existingChallenge, desiredChallenge);
                        updated++;
                    }

                    RecordEarthSeededEntity(earthDb, seededMap, EarthChallengeEntityType, challengeKey, desiredHash);
                }
                else
                {
                    var currentHash = ComputeChallengeHash(existingChallenge);
                    if (currentHash == desiredHash)
                    {
                        RecordEarthSeededEntity(earthDb, seededMap, EarthChallengeEntityType, challengeKey, desiredHash);
                    }
                    else
                    {
                        RecordEarthSeededEntity(earthDb, seededMap, EarthChallengeEntityType, challengeKey, UserModifiedSentinel);
                        skippedModified++;
                    }
                }
            }
            else if (existingChallenge is null)
            {
                skippedDeleted++;
            }
            else
            {
                var currentHash = ComputeChallengeHash(existingChallenge);
                if (currentHash != tracked.ContentHash)
                {
                    skippedModified++;
                }
                else if (desiredHash != tracked.ContentHash)
                {
                    ApplyChallenge(existingChallenge, desiredChallenge);
                    tracked.ContentHash = desiredHash;
                    updated++;
                }
            }
        }

        // sync resource pack assets
        foreach (var (resourcePackPath, diskFilePath) in desiredAssets)
        {
            seenKeys.Add((EarthAssetEntityType, resourcePackPath));

            var assetBytes = await File.ReadAllBytesAsync(diskFilePath, cancellationToken);
            var desiredHash = ComputeBytesHash(assetBytes);

            existingAssets.TryGetValue(resourcePackPath, out var existingAsset);
            seededMap.TryGetValue((EarthAssetEntityType, resourcePackPath), out var tracked);

            if (backfillOnly)
            {
                var hashToRecord = existingAsset is null
                    ? desiredHash
                    : ComputeBytesHash(existingAsset.Data) == desiredHash
                        ? desiredHash
                        : UserModifiedSentinel;

                RecordEarthSeededEntity(earthDb, seededMap, EarthAssetEntityType, resourcePackPath, hashToRecord);
                continue;
            }

            if (tracked is null)
            {
                if (existingAsset is null)
                {
                    var assetEF = new ResourcePackAssetEF
                    {
                        Path = resourcePackPath,
                        Data = assetBytes,
                    };
                    earthDb.ResourcePackAssets.Add(assetEF);
                    existingAssets[resourcePackPath] = assetEF;
                    RecordEarthSeededEntity(earthDb, seededMap, EarthAssetEntityType, resourcePackPath, desiredHash);
                    inserted++;
                }
                else if (bootstrapUpdateExisting)
                {
                    if (ComputeBytesHash(existingAsset.Data) != desiredHash)
                    {
                        existingAsset.Data = assetBytes;
                        updated++;
                    }

                    RecordEarthSeededEntity(earthDb, seededMap, EarthAssetEntityType, resourcePackPath, desiredHash);
                }
                else
                {
                    if (ComputeBytesHash(existingAsset.Data) == desiredHash)
                    {
                        RecordEarthSeededEntity(earthDb, seededMap, EarthAssetEntityType, resourcePackPath, desiredHash);
                    }
                    else
                    {
                        RecordEarthSeededEntity(earthDb, seededMap, EarthAssetEntityType, resourcePackPath, UserModifiedSentinel);
                        skippedModified++;
                    }
                }
            }
            else if (existingAsset is null)
            {
                skippedDeleted++;
            }
            else
            {
                var currentHash = ComputeBytesHash(existingAsset.Data);
                if (currentHash != tracked.ContentHash)
                {
                    skippedModified++;
                }
                else if (desiredHash != tracked.ContentHash)
                {
                    existingAsset.Data = assetBytes;
                    tracked.ContentHash = desiredHash;
                    updated++;
                }
            }
        }

        // sync resource pack translations
        foreach (var ((language, key), value) in desiredTranslations)
        {
            var translationEntityKey = FormatTranslationKey(language, key);
            seenKeys.Add((EarthTranslationEntityType, translationEntityKey));

            var desiredHash = ComputeStringHash(value);

            existingTranslations.TryGetValue((language, key), out var existingTranslation);
            seededMap.TryGetValue((EarthTranslationEntityType, translationEntityKey), out var tracked);

            if (backfillOnly)
            {
                var hashToRecord = existingTranslation is null
                    ? desiredHash
                    : ComputeStringHash(existingTranslation.Value) == desiredHash
                        ? desiredHash
                        : UserModifiedSentinel;

                RecordEarthSeededEntity(earthDb, seededMap, EarthTranslationEntityType, translationEntityKey, hashToRecord);
                continue;
            }

            if (tracked is null)
            {
                if (existingTranslation is null)
                {
                    var translationEF = new ResourcePackTranslationEF
                    {
                        Language = language,
                        Key = key,
                        Value = value,
                    };
                    earthDb.ResourcePackTranslations.Add(translationEF);
                    existingTranslations[(language, key)] = translationEF;
                    RecordEarthSeededEntity(earthDb, seededMap, EarthTranslationEntityType, translationEntityKey, desiredHash);
                    inserted++;
                }
                else if (bootstrapUpdateExisting)
                {
                    if (ComputeStringHash(existingTranslation.Value) != desiredHash)
                    {
                        existingTranslation.Value = value;
                        updated++;
                    }

                    RecordEarthSeededEntity(earthDb, seededMap, EarthTranslationEntityType, translationEntityKey, desiredHash);
                }
                else
                {
                    if (ComputeStringHash(existingTranslation.Value) == desiredHash)
                    {
                        RecordEarthSeededEntity(earthDb, seededMap, EarthTranslationEntityType, translationEntityKey, desiredHash);
                    }
                    else
                    {
                        RecordEarthSeededEntity(earthDb, seededMap, EarthTranslationEntityType, translationEntityKey, UserModifiedSentinel);
                        skippedModified++;
                    }
                }
            }
            else if (existingTranslation is null)
            {
                skippedDeleted++;
            }
            else
            {
                var currentHash = ComputeStringHash(existingTranslation.Value);
                if (currentHash != tracked.ContentHash)
                {
                    skippedModified++;
                }
                else if (desiredHash != tracked.ContentHash)
                {
                    existingTranslation.Value = value;
                    tracked.ContentHash = desiredHash;
                    updated++;
                }
            }
        }

        // remove untouched entries that were removed from staticdata (challenges before seasons)
        if (!backfillOnly)
        {
            foreach (var tracked in seededRows.Where(row => row.EntityType == EarthChallengeEntityType))
            {
                if (seenKeys.Contains((tracked.EntityType, tracked.EntityKey)))
                {
                    continue;
                }

                if (!Guid.TryParse(tracked.EntityKey, out var challengeId) || !existingChallenges.TryGetValue(challengeId, out var existingChallenge))
                {
                    earthDb.SeededEntities.Remove(tracked);
                    continue;
                }

                if (ComputeChallengeHash(existingChallenge) == tracked.ContentHash)
                {
                    earthDb.Challenges.Remove(existingChallenge);
                    earthDb.SeededEntities.Remove(tracked);
                    existingChallenges.Remove(challengeId);
                    removed++;
                }
                else
                {
                    earthDb.SeededEntities.Remove(tracked);
                    skippedModified++;
                }
            }

            foreach (var tracked in seededRows.Where(row => row.EntityType == EarthSeasonEntityType))
            {
                if (seenKeys.Contains((tracked.EntityType, tracked.EntityKey)))
                {
                    continue;
                }

                if (!Guid.TryParse(tracked.EntityKey, out var seasonId) || !existingSeasons.TryGetValue(seasonId, out var existingSeason))
                {
                    earthDb.SeededEntities.Remove(tracked);
                    continue;
                }

                var hasRemainingChallenges = existingChallenges.Values.Any(challenge => challenge.SeasonId == seasonId);
                if (!existingSeason.IsActive && !hasRemainingChallenges && ComputeSeasonHash(existingSeason) == tracked.ContentHash)
                {
                    earthDb.Seasons.Remove(existingSeason);
                    earthDb.SeededEntities.Remove(tracked);
                    existingSeasons.Remove(seasonId);
                    removed++;
                }
                else
                {
                    earthDb.SeededEntities.Remove(tracked);
                    skippedModified++;
                }
            }

            foreach (var tracked in seededRows.Where(row => row.EntityType == EarthAssetEntityType))
            {
                if (seenKeys.Contains((tracked.EntityType, tracked.EntityKey)))
                {
                    continue;
                }

                if (!existingAssets.TryGetValue(tracked.EntityKey, out var existingAsset))
                {
                    earthDb.SeededEntities.Remove(tracked);
                    continue;
                }

                if (ComputeBytesHash(existingAsset.Data) == tracked.ContentHash)
                {
                    earthDb.ResourcePackAssets.Remove(existingAsset);
                    earthDb.SeededEntities.Remove(tracked);
                    removed++;
                }
                else
                {
                    earthDb.SeededEntities.Remove(tracked);
                    skippedModified++;
                }
            }

            foreach (var tracked in seededRows.Where(row => row.EntityType == EarthTranslationEntityType))
            {
                if (seenKeys.Contains((tracked.EntityType, tracked.EntityKey)))
                {
                    continue;
                }

                if (!TryParseTranslationKey(tracked.EntityKey, out var language, out var key)
                    || !existingTranslations.TryGetValue((language, key), out var existingTranslation))
                {
                    earthDb.SeededEntities.Remove(tracked);
                    continue;
                }

                if (ComputeStringHash(existingTranslation.Value) == tracked.ContentHash)
                {
                    earthDb.ResourcePackTranslations.Remove(existingTranslation);
                    earthDb.SeededEntities.Remove(tracked);
                    removed++;
                }
                else
                {
                    earthDb.SeededEntities.Remove(tracked);
                    skippedModified++;
                }
            }
        }

        await earthDb.SaveChangesAsync(cancellationToken);

        return (inserted, updated, removed, skippedModified, skippedDeleted);
    }

    private static void RecordEarthSeededEntity(EarthDbContext earthDb, Dictionary<(string EntityType, string EntityKey), Db.Earth.Models.SeededEntity> seededMap, string entityType, string entityKey, string contentHash)
    {
        var entry = new Db.Earth.Models.SeededEntity
        {
            EntityType = entityType,
            EntityKey = entityKey,
            ContentHash = contentHash,
        };
        earthDb.SeededEntities.Add(entry);
        seededMap[(entityType, entityKey)] = entry;
    }

    private static void ApplyChallenge(ChallengeDefinitionEF target, ChallengeDefinitionEF source)
    {
        target.SeasonId = source.SeasonId;
        target.Category = source.Category;
        target.Duration = source.Duration;
        target.Type = source.Type;
        target.CategoryKey = source.CategoryKey;
        target.Rarity = source.Rarity;
        target.Weight = source.Weight;
        target.IsEnabled = source.IsEnabled;
        target.ParentId = source.ParentId;
        target.PrerequisiteIds = [.. source.PrerequisiteIds];
        target.PrerequisiteLogicalCondition = source.PrerequisiteLogicalCondition;
        target.Order = source.Order;
        target.TotalThreshold = source.TotalThreshold;
        target.ObjectiveType = source.ObjectiveType;
        target.ObjectiveTarget = source.ObjectiveTarget;
        target.ObjectiveMetadata = source.ObjectiveMetadata;
        target.IsFinalSeasonChallenge = source.IsFinalSeasonChallenge;
        target.Rewards = source.Rewards.DeepCopy();
    }

    private static string FormatTranslationKey(string language, string key)
        => $"{language}|{key}";

    private static bool TryParseTranslationKey(string compositeKey, out string language, out string key)
    {
        var separatorIndex = compositeKey.IndexOf('|');
        if (separatorIndex <= 0)
        {
            language = string.Empty;
            key = string.Empty;
            return false;
        }

        language = compositeKey[..separatorIndex];
        key = compositeKey[(separatorIndex + 1)..];
        return true;
    }

    private static Db.Earth.Models.Common.Rewards ConvertRewards(ChallengesCatalog.Rewards rewards)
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

    private static LogicalConditionEF MapLogicalCondition(LogicalCondition condition)
        => condition switch
        {
            LogicalCondition.And => LogicalConditionEF.And,
            LogicalCondition.Or => LogicalConditionEF.Or,
            _ => throw new InvalidEnumArgumentException(nameof(condition), (int)condition, typeof(LogicalCondition)),
        };

    private static Db.Earth.Models.Common.RarityEF MapChallengeRarity(ChallengeRarity rarity)
        => rarity switch
        {
            ChallengeRarity.Common => Db.Earth.Models.Common.RarityEF.Common,
            ChallengeRarity.Uncommon => Db.Earth.Models.Common.RarityEF.Uncommon,
            ChallengeRarity.Rare => Db.Earth.Models.Common.RarityEF.Rare,
            ChallengeRarity.Epic => Db.Earth.Models.Common.RarityEF.Epic,
            ChallengeRarity.Legendary => Db.Earth.Models.Common.RarityEF.Legendary,
            _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(ChallengeRarity)),
        };

    private static ObjectiveTypeEF MapObjectiveType(ObjectiveType type)
        => type switch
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
