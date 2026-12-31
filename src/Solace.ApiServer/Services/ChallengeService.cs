using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Challenges;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.ApiServer.Services;

internal sealed partial class ChallengeService : IAsyncDisposable
{
    private readonly SeasonService _seasonService;
    private readonly ObjectStoreClient _objectStore;
    private readonly StaticDataProvider _staticData;
    private readonly TimeProvider _timeProvider;
    private readonly IConfiguration _configuration;
    private readonly ILogger<ChallengeService> _logger;

    private List<ChallengeDefinitionEF>? _cachedJournalChallenges;
    private List<ChallengeDefinitionEF>? _cachedOobeChallenges;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private Subscriber? _subscriber;

    public ChallengeService(
        SeasonService seasonService,
        ObjectStoreClient objectStore,
        StaticDataProvider staticData,
        TimeProvider timeProvider,
        IConfiguration configuration,
        ILogger<ChallengeService> logger)
    {
        _seasonService = seasonService;
        _objectStore = objectStore;
        _staticData = staticData;
        _timeProvider = timeProvider;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task InitializeAsync(EventBusClient eventBusClient)
        => _subscriber = await eventBusClient.AddSubscriberAsync(
            "challenges",
            HandleEvent,
            async exception =>
            {
                if (exception is not null)
                {
                    LogSubscriberError(_logger, exception);
                }
            });

    private async Task HandleEvent(SubscriberEvent @event, CancellationToken cancellationToken = default)
    {
        if (@event.Type is "challenges_data_updated")
        {
            LogChallengesDataUpdated(_logger);
            _cachedJournalChallenges = null;
            _cachedOobeChallenges = null;
            InvalidateAssignmentDefinitionCaches();
        }
    }

    private async Task<List<ChallengeDefinitionEF>> GetJournalChallengesAsync(EarthDbContext earthDb, CancellationToken cancellationToken = default)
        => await GetOrLoadCachedDefinitionsAsync(
            () => _cachedJournalChallenges,
            value => _cachedJournalChallenges = value,
            cancellationToken => earthDb.Challenges
                .AsNoTracking()
                .Where(challenge => challenge.Type == ChallengeTypeEF.Journal && challenge.IsEnabled)
                .OrderBy(challenge => challenge.Order)
                .ThenBy(challenge => challenge.Id)
                .ToListAsync(cancellationToken),
            cancellationToken);

    private async Task<List<ChallengeDefinitionEF>> GetOobeChallengesAsync(EarthDbContext earthDb, CancellationToken cancellationToken = default)
        => await GetOrLoadCachedDefinitionsAsync(
            () => _cachedOobeChallenges,
            value => _cachedOobeChallenges = value,
            cancellationToken => earthDb.Challenges
                .AsNoTracking()
                .Where(challenge => challenge.Duration == ChallengeDurationEF.OOBE && challenge.IsEnabled)
                .OrderBy(challenge => challenge.Order)
                .ThenBy(challenge => challenge.Id)
                .ToListAsync(cancellationToken),
            cancellationToken);

    private async Task<List<ChallengeDefinitionEF>> GetOrLoadCachedDefinitionsAsync(
        Func<List<ChallengeDefinitionEF>?> getter,
        Action<List<ChallengeDefinitionEF>> setter,
        Func<CancellationToken, Task<List<ChallengeDefinitionEF>>> loader,
        CancellationToken cancellationToken)
    {
        var cached = getter();
        if (cached is not null)
        {
            return cached;
        }

        await _cacheLock.WaitAsync(cancellationToken);
        try
        {
            cached = getter();
            if (cached is not null)
            {
                return cached;
            }

            var loaded = await loader(cancellationToken);
            setter(loaded);
            return loaded;
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    internal static int ComputePercentComplete(int currentCount, int totalThreshold, int zeroThresholdFallback = 0)
        => totalThreshold > 0
            ? int.Clamp(currentCount * 100 / totalThreshold, 0, 100)
            : zeroThresholdFallback;

    public async Task<(ChallengesResponse Response, bool HasUpdates)> GetChallengesResponseAsync(EarthDbContext earthDb, Guid profileId, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var challengeRecords = new Dictionary<Guid, ChallengeRecord>();

        var (activeSeasonChallengeId, hasUpdates, seasonUnlockedJournalItems) = await _seasonService.AppendSeasonChallengeRecordsAsync(earthDb, profileId, challengeRecords, results, cancellationToken);

        var journalUpdated = await AppendJournalChallengeRecordsAsync(earthDb, profileId, challengeRecords, seasonUnlockedJournalItems, results, cancellationToken);

        if (journalUpdated)
        {
            hasUpdates = true;
        }

        var assignmentsUpdated = await AppendAssignmentChallengeRecordsAsync(earthDb, profileId, challengeRecords, results, cancellationToken);

        if (assignmentsUpdated)
        {
            hasUpdates = true;
        }

        await AppendOobeChallengeRecordsAsync(earthDb, profileId, challengeRecords, cancellationToken);

        return (new ChallengesResponse(challengeRecords, activeSeasonChallengeId), hasUpdates);
    }

    public async Task<bool> SetActiveSeasonChallengeAsync(EarthDbContext earthDb, Guid profileId, Guid challengeId, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var (success, unlockedJournalItems) = await _seasonService.SetActiveSeasonChallengeAsync(earthDb, profileId, challengeId, results, cancellationToken);

        if (success && unlockedJournalItems.Count > 0)
        {
            await TrackObjectiveProgressAsync(earthDb, profileId, ObjectiveTypeEF.JournalItemUnlocked, unlockedJournalItems, results, cancellationToken);
        }

        return success;
    }

    public async Task TrackObjectiveProgressAsync(EarthDbContext earthDb, Guid profileId, ObjectiveTypeEF objectiveType, Guid? targetId, int amount, ResultsEF.Builder results, CancellationToken cancellationToken = default)
        => await TrackObjectiveProgressAsync(earthDb, profileId, objectiveType, targetId, amount, contextMetadata: null, results, cancellationToken);

    public async Task TrackObjectiveProgressAsync(EarthDbContext earthDb, Guid profileId, ObjectiveTypeEF objectiveType, Guid? targetId, int amount, string? contextMetadata, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        if (amount <= 0)
        {
            return;
        }

        await TrackObjectiveProgressCoreAsync(earthDb, profileId, objectiveType, targetId is { } id ? [id] : [], amount, contextMetadata, results, cancellationToken);
    }

    public async Task TrackObjectiveProgressAsync(EarthDbContext earthDb, Guid profileId, ObjectiveTypeEF objectiveType, IReadOnlyCollection<Guid> targetIds, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        if (targetIds.Count is 0)
        {
            return;
        }

        await TrackObjectiveProgressCoreAsync(earthDb, profileId, objectiveType, targetIds, amountPerTarget: 1, contextMetadata: null, results, cancellationToken);
    }

    private async Task TrackObjectiveProgressCoreAsync(EarthDbContext earthDb, Guid profileId, ObjectiveTypeEF objectiveType, IReadOnlyCollection<Guid> targetIds, int amountPerTarget, string? contextMetadata, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var ownTransaction = earthDb.Database.CurrentTransaction is null;
        await using var transaction = ownTransaction
            ? await earthDb.Database.BeginTransactionAsync(cancellationToken)
            : null;

        try
        {
            var now = _timeProvider.GetUtcNow();
            var seasonUpdated = false;
            List<Guid> unlockedJournalItems = [];

            if (targetIds.Count is 0)
            {
                var (updated, rewardUnlocks) = await _seasonService.TrackSeasonObjectiveProgressAsync(earthDb, profileId, objectiveType, null, amountPerTarget, contextMetadata, results, now, cancellationToken);

                seasonUpdated = updated;
                unlockedJournalItems.AddRange(rewardUnlocks);
            }
            else
            {
                foreach (var targetId in targetIds)
                {
                    var (updated, rewardUnlocks) = await _seasonService.TrackSeasonObjectiveProgressAsync(earthDb, profileId, objectiveType, targetId, amountPerTarget, contextMetadata, results, now, cancellationToken);

                    if (updated)
                    {
                        seasonUpdated = true;
                    }

                    unlockedJournalItems.AddRange(rewardUnlocks);
                }
            }

            var assignmentsUpdated = await TrackAssignmentObjectiveProgressAsync(earthDb, profileId, objectiveType, targetIds, amountPerTarget, contextMetadata, now, cancellationToken);

            var oobeUpdated = await TrackOobeObjectiveProgressAsync(earthDb, profileId, objectiveType, targetIds, amountPerTarget, contextMetadata, results, now, unlockedJournalItems, cancellationToken);

            if (objectiveType is ObjectiveTypeEF.JournalItemUnlocked && targetIds.Count > 0)
            {
                unlockedJournalItems.AddRange(targetIds);
            }

            var journalUpdated = false;
            if (unlockedJournalItems.Count > 0)
            {
                journalUpdated = await ProcessJournalItemUnlocksAsync(earthDb, profileId, unlockedJournalItems, results, now, cancellationToken);

                // If rewards unlocked new journal items (and we weren't already tracking JournalItemUnlocked), also update Daily/Tappable JournalItemUnlocked challenges
                if (objectiveType is not ObjectiveTypeEF.JournalItemUnlocked
                    && await TrackAssignmentObjectiveProgressAsync(earthDb, profileId, ObjectiveTypeEF.JournalItemUnlocked, unlockedJournalItems, amountPerTarget: 1, contextMetadata: null, now, cancellationToken))
                {
                    assignmentsUpdated = true;
                }
            }

            if (seasonUpdated || journalUpdated || assignmentsUpdated || oobeUpdated)
            {
                results.Challenges();
                results.Tokens();
                await earthDb.SaveChangesAsync(cancellationToken);
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException) when (transaction is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private async Task AppendOobeChallengeRecordsAsync(EarthDbContext earthDb, Guid profileId, Dictionary<Guid, ChallengeRecord> challengeRecords, CancellationToken cancellationToken = default)
    {
        var oobeChallenges = await GetOobeChallengesAsync(earthDb, cancellationToken);
        if (oobeChallenges.Count is 0)
        {
            return;
        }

        var hasOobeChallengesVisible = await earthDb.Tokens
            .OfType<TutorialTokenEF>()
            .AsNoTracking()
            .AnyAsync(token => token.ProfileId == profileId && token.Kind == TutorialTokenKindEF.OobeChallengesVisible, cancellationToken);

        if (!hasOobeChallengesVisible)
        {
            return;
        }

        var challengeIds = oobeChallenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsNoTracking()
            .Where(progress => progress.ProfileId == profileId && challengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(progress => progress.ChallengeId, cancellationToken);

        var challengeDefs = oobeChallenges.ToDictionary(challenge => challenge.Id);

        foreach (var challenge in oobeChallenges)
        {
            progressByChallengeId.TryGetValue(challenge.Id, out var progress);
            var state = EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
            var currentCount = progress?.CurrentCount ?? 0;
            var isComplete = state is ChallengeStateEF.Completed;

            challengeRecords[challenge.Id] = new ChallengeRecord(
                challenge.Id.ToString(),
                challenge.ParentId?.ToString(),
                Guid.Empty.ToString(),
                ChallengeDuration.OOBE,
                ChallengeType.Regular,
                challenge.CategoryKey ?? "activity",
                null,
                challenge.Order,
                null,
                ChallengeState.FromDb(state),
                isComplete,
                ComputePercentComplete(currentCount, challenge.TotalThreshold),
                currentCount,
                challenge.TotalThreshold,
                [.. challenge.PrerequisiteIds.Select(id => id.ToString())],
                Types.Challenges.LogicalCondition.FromDb(challenge.PrerequisiteLogicalCondition),
                Rewards.FromDBRewardsModel(challenge.Rewards).ToApiResponse(),
                [with(StringComparer.Ordinal)]
            );
        }
    }

    private async Task<bool> TrackOobeObjectiveProgressAsync(EarthDbContext earthDb, Guid profileId, ObjectiveTypeEF objectiveType, IReadOnlyCollection<Guid> targetIds, int amountPerTarget, string? contextMetadata, ResultsEF.Builder results, DateTimeOffset now, List<Guid> newlyUnlockedJournalItems, CancellationToken cancellationToken = default)
    {
        var oobeChallenges = await GetOobeChallengesAsync(earthDb, cancellationToken);
        if (oobeChallenges.Count is 0)
        {
            return false;
        }

        var matchingChallenges = oobeChallenges
            .Where(challenge => challenge.ObjectiveType == objectiveType
                && (challenge.ObjectiveMetadata is null || string.Equals(challenge.ObjectiveMetadata, contextMetadata, StringComparison.OrdinalIgnoreCase))
                && (challenge.ObjectiveTarget is null || (targetIds.Count > 0 && targetIds.Contains(challenge.ObjectiveTarget.Value))))
            .ToList();

        if (matchingChallenges.Count is 0)
        {
            return false;
        }

        var hasOobeChallengesVisible = await earthDb.Tokens
            .OfType<TutorialTokenEF>()
            .AsNoTracking()
            .AnyAsync(token => token.ProfileId == profileId && token.Kind == TutorialTokenKindEF.OobeChallengesVisible, cancellationToken);

        if (!hasOobeChallengesVisible)
        {
            return false;
        }

        var allChallengeIds = oobeChallenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsTracking()
            .Where(progress => progress.ProfileId == profileId && allChallengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(progress => progress.ChallengeId, cancellationToken);

        var challengeDefs = oobeChallenges.ToDictionary(challenge => challenge.Id);
        var anyUpdated = false;

        foreach (var challenge in matchingChallenges)
        {
            if (progressByChallengeId.TryGetValue(challenge.Id, out var existing) && existing.IsComplete)
            {
                continue;
            }

            var state = EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
            if (state is not ChallengeStateEF.Active)
            {
                continue;
            }

            var increment = challenge.ObjectiveTarget is { } requiredTarget
                ? targetIds.Count(id => id == requiredTarget) * amountPerTarget
                : (targetIds.Count > 0 ? targetIds.Count * amountPerTarget : amountPerTarget);

            if (increment <= 0)
            {
                continue;
            }

            if (existing is null)
            {
                existing = new PlayerChallengeProgressEF
                {
                    ProfileId = profileId,
                    ChallengeId = challenge.Id,
                    CurrentCount = 0,
                    State = ChallengeStateEF.Active,
                    IsComplete = false,
                };

                earthDb.PlayerChallengeProgresses.Add(existing);
                progressByChallengeId[challenge.Id] = existing;
            }

            var previousCount = existing.CurrentCount;
            var newCount = int.Min(previousCount + increment, challenge.TotalThreshold);
            if (newCount <= previousCount)
            {
                continue;
            }

            existing.CurrentCount = newCount;
            anyUpdated = true;

            if (existing.CurrentCount >= challenge.TotalThreshold)
            {
                existing.IsComplete = true;
                existing.State = ChallengeStateEF.Completed;
                existing.CompletedAt = now;

                await CompleteChallengeCoreAsync(earthDb, profileId, challenge, previousCount, existing.CurrentCount, challenge.Category, ChallengeDurationEF.OOBE, expirationTime: null, isFinalSeasonChallenge: null, results, now, _objectStore, _staticData, newlyUnlockedJournalItems, cancellationToken);
            }
            else
            {
                await UpsertChallengeProgressTokenAsync(earthDb, profileId, challenge.Id, previousCount, existing.CurrentCount, challenge.TotalThreshold, challenge.Category, referenceId: null, cancellationToken);
            }
        }

        return anyUpdated;
    }

    private async Task<bool> AppendJournalChallengeRecordsAsync(EarthDbContext earthDb, Guid profileId, Dictionary<Guid, ChallengeRecord> challengeRecords, IReadOnlyCollection<Guid> newlyUnlockedItems, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var journalChallenges = await GetJournalChallengesAsync(earthDb, cancellationToken);
        if (journalChallenges.Count is 0)
        {
            return false;
        }

        var challengeIds = journalChallenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsTracking()
            .Where(progress => progress.ProfileId == profileId && challengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(progress => progress.ChallengeId, cancellationToken);

        var challengeDefs = journalChallenges.ToDictionary(challenge => challenge.Id);
        var now = _timeProvider.GetUtcNow();

        var anyUpdated = false;
        var hasIncomplete = journalChallenges.Any(challenge => !progressByChallengeId.TryGetValue(challenge.Id, out var progress) || !progress.IsComplete);

        if (hasIncomplete)
        {
            var discoveredItemIds = await GetPlayerDiscoveredItemIdsAsync(earthDb, profileId, newlyUnlockedItems, cancellationToken);
            List<Guid> rewardUnlockedItems = [];

            anyUpdated = await SyncJournalChallengesCoreAsync(earthDb, profileId, journalChallenges, progressByChallengeId, challengeDefs, discoveredItemIds, results, now, rewardUnlockedItems, cancellationToken);

            while (rewardUnlockedItems.Count > 0)
            {
                var nextBatch = rewardUnlockedItems;
                rewardUnlockedItems = [];
                foreach (var itemId in nextBatch)
                {
                    discoveredItemIds.Add(itemId);
                }

                if (await SyncJournalChallengesCoreAsync(earthDb, profileId, journalChallenges, progressByChallengeId, challengeDefs, discoveredItemIds, results, now, rewardUnlockedItems, cancellationToken))
                {
                    anyUpdated = true;
                }
            }

            if (anyUpdated)
            {
                results.Challenges();
                results.Tokens();
                await earthDb.SaveChangesAsync(cancellationToken);
            }
        }

        foreach (var challenge in journalChallenges)
        {
            if (string.IsNullOrWhiteSpace(challenge.CategoryKey))
            {
                continue;
            }

            progressByChallengeId.TryGetValue(challenge.Id, out var progress);
            var state = EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
            var currentCount = progress?.CurrentCount ?? 0;
            var isComplete = state is ChallengeStateEF.Completed;

            var groupId = challenge.ObjectiveTarget
                ?? _staticData.Catalog.ItemJournalGroupsCatalog.GetGroupId(challenge.CategoryKey)
                ?? Guid.Empty;

            challengeRecords[challenge.Id] = new ChallengeRecord(
                challenge.Id.ToString(),
                challenge.ParentId?.ToString(),
                groupId.ToString(),
                ChallengeDuration.FromDb(challenge.Duration),
                ChallengeType.Journal,
                challenge.CategoryKey,
                null,
                challenge.Order,
                null,
                ChallengeState.FromDb(state),
                isComplete,
                ComputePercentComplete(currentCount, challenge.TotalThreshold),
                currentCount,
                challenge.TotalThreshold,
                [.. challenge.PrerequisiteIds.Select(id => id.ToString())],
                Types.Challenges.LogicalCondition.FromDb(challenge.PrerequisiteLogicalCondition),
                Rewards.FromDBRewardsModel(challenge.Rewards).ToApiResponse(),
                [with(StringComparer.Ordinal)]
            );
        }

        return anyUpdated;
    }

    private async Task<bool> ProcessJournalItemUnlocksAsync(EarthDbContext earthDb, Guid profileId, IReadOnlyCollection<Guid> initialUnlockedItemIds, ResultsEF.Builder results, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var journalChallenges = await GetJournalChallengesAsync(earthDb, cancellationToken);
        if (journalChallenges.Count is 0)
        {
            return false;
        }

        var affectedGroups = CollectAffectedJournalGroups(initialUnlockedItemIds);
        if (affectedGroups.Count is 0)
        {
            return false;
        }

        var matchingChallenges = journalChallenges
            .Where(challenge => challenge.CategoryKey is not null && affectedGroups.Contains(challenge.CategoryKey))
            .ToList();

        if (matchingChallenges.Count is 0)
        {
            return false;
        }

        var allChallengeIds = journalChallenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsTracking()
            .Where(progress => progress.ProfileId == profileId && allChallengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(progress => progress.ChallengeId, cancellationToken);

        var challengeDefs = journalChallenges.ToDictionary(challenge => challenge.Id);
        var discoveredItemIds = await GetPlayerDiscoveredItemIdsAsync(earthDb, profileId, initialUnlockedItemIds, cancellationToken);

        var anyUpdated = false;
        var currentTargets = matchingChallenges;

        while (currentTargets.Count > 0)
        {
            List<Guid> rewardUnlockedItems = [];

            var batchUpdated = await SyncJournalChallengesCoreAsync(earthDb, profileId, currentTargets, progressByChallengeId, challengeDefs, discoveredItemIds, results, now, rewardUnlockedItems, cancellationToken);

            if (batchUpdated)
            {
                anyUpdated = true;
            }

            if (rewardUnlockedItems.Count is 0)
            {
                break;
            }

            foreach (var itemId in rewardUnlockedItems)
            {
                discoveredItemIds.Add(itemId);
            }

            var nextGroups = CollectAffectedJournalGroups(rewardUnlockedItems);
            currentTargets = nextGroups.Count > 0
                ? [.. journalChallenges.Where(challenge => challenge.CategoryKey is not null && nextGroups.Contains(challenge.CategoryKey))]
                : [];
        }

        return anyUpdated;
    }

    private HashSet<string> CollectAffectedJournalGroups(IReadOnlyCollection<Guid> itemIds)
    {
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var itemId in itemIds)
        {
            var item = _staticData.Catalog.ItemsCatalog.GetItem(itemId);
            if (item?.JournalEntry is { Group: { Length: > 0 } groupName })
            {
                groups.Add(groupName);
            }
        }

        return groups;
    }

    private static async Task<HashSet<Guid>> GetPlayerDiscoveredItemIdsAsync(EarthDbContext earthDb, Guid profileId, IReadOnlyCollection<Guid> extraItemIds, CancellationToken cancellationToken = default)
    {
        var dbItemIds = await earthDb.JournalEntries
            .AsNoTracking()
            .Where(entry => entry.ProfileId == profileId)
            .Select(entry => entry.ItemId)
            .ToListAsync(cancellationToken);

        var discovered = new HashSet<Guid>(dbItemIds);

        foreach (var entry in earthDb.ChangeTracker.Entries<ItemJournalEntryEF>())
        {
            if (entry.State is EntityState.Added && entry.Entity.ProfileId == profileId)
            {
                discovered.Add(entry.Entity.ItemId);
            }
        }

        foreach (var itemId in extraItemIds)
        {
            discovered.Add(itemId);
        }

        return discovered;
    }

    private async Task<bool> SyncJournalChallengesCoreAsync(EarthDbContext earthDb, Guid profileId, IReadOnlyList<ChallengeDefinitionEF> challengesToEvaluate, Dictionary<Guid, PlayerChallengeProgressEF> progressByChallengeId, Dictionary<Guid, ChallengeDefinitionEF> allChallengeDefs, HashSet<Guid> discoveredItemIds, ResultsEF.Builder results, DateTimeOffset now, List<Guid> newlyUnlockedJournalItems, CancellationToken cancellationToken = default)
    {
        var anyUpdated = false;

        foreach (var challenge in challengesToEvaluate)
        {
            if (string.IsNullOrWhiteSpace(challenge.CategoryKey))
            {
                continue;
            }

            if (progressByChallengeId.TryGetValue(challenge.Id, out var existing) && existing.IsComplete)
            {
                continue;
            }

            var state = EvaluateChallengeState(challenge, progressByChallengeId, allChallengeDefs);
            if (state is not ChallengeStateEF.Active)
            {
                continue;
            }

            var groupItems = _staticData.Catalog.ItemsCatalog.GetItemIdsInJournalGroup(challenge.CategoryKey);
            if (groupItems.Count is 0)
            {
                continue;
            }

            var matchedCount = 0;
            foreach (var itemId in groupItems)
            {
                if (discoveredItemIds.Contains(itemId))
                {
                    matchedCount++;
                }
            }

            var targetCount = int.Min(matchedCount, challenge.TotalThreshold);
            var previousCount = existing?.CurrentCount ?? 0;

            if (targetCount <= previousCount)
            {
                continue;
            }

            if (existing is null)
            {
                existing = new PlayerChallengeProgressEF
                {
                    ProfileId = profileId,
                    ChallengeId = challenge.Id,
                    CurrentCount = 0,
                    State = ChallengeStateEF.Active,
                    IsComplete = false,
                };

                earthDb.PlayerChallengeProgresses.Add(existing);
                progressByChallengeId[challenge.Id] = existing;
            }

            existing.CurrentCount = targetCount;
            anyUpdated = true;

            if (existing.CurrentCount >= challenge.TotalThreshold)
            {
                existing.IsComplete = true;
                existing.State = ChallengeStateEF.Completed;
                existing.CompletedAt = now;

                await CompleteChallengeCoreAsync(earthDb, profileId, challenge, previousCount, existing.CurrentCount, ChallengeCategoryEF.Journal, challenge.Duration, expirationTime: null, isFinalSeasonChallenge: null, results, now, _objectStore, _staticData, newlyUnlockedJournalItems, cancellationToken);
            }
            else
            {
                await UpsertChallengeProgressTokenAsync(earthDb, profileId, challenge.Id, previousCount, existing.CurrentCount, challenge.TotalThreshold, ChallengeCategoryEF.Journal, referenceId: null, cancellationToken);
            }
        }

        return anyUpdated;
    }

    internal static async Task CompleteChallengeCoreAsync(EarthDbContext earthDb, Guid profileId, ChallengeDefinitionEF challenge, int previousCount, int currentCount, ChallengeCategoryEF category, ChallengeDurationEF duration, DateTimeOffset? expirationTime, bool? isFinalSeasonChallenge, ResultsEF.Builder results, DateTimeOffset now, ObjectStoreClient objectStore, StaticDataProvider staticData, List<Guid> newlyUnlockedJournalItems, CancellationToken cancellationToken = default)
    {
        var rewards = Rewards.FromDBRewardsModel(challenge.Rewards);
        await rewards.ToRedeemQueryAsync(earthDb, results, objectStore, profileId, now, staticData, challengeService: null, newlyUnlockedJournalItemsCollector: newlyUnlockedJournalItems, cancellationToken: cancellationToken);

        var activityLogEntry = isFinalSeasonChallenge is { } isFinal
            ? new ChallengeCompletedEntryEF(profileId, now, challenge.Rewards, challenge.Id, duration, challenge.Order, isFinal)
            : new ChallengeCompletedEntryEF(profileId, now, challenge.Rewards, challenge.Id, duration);

        await ActivityLogUtils.AddEntryAsync(earthDb, results, profileId, activityLogEntry, cancellationToken);
        await PlayerStatisticsUtils.IncrementAsync(earthDb, profileId, challengesCompleted: 1, cancellationToken: cancellationToken);

        await UpsertChallengeProgressTokenAsync(earthDb, profileId, challenge.Id, previousCount, currentCount, challenge.TotalThreshold, category, referenceId: null, cancellationToken);

        earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, challenge.Id, expirationTime));
    }

    internal static async Task UpsertChallengeProgressTokenAsync(EarthDbContext earthDb, Guid profileId, Guid challengeId, int previousCount, int currentCount, int totalThreshold, ChallengeCategoryEF category, Guid? referenceId, CancellationToken cancellationToken = default)
    {
        var existingTokens = await earthDb.Tokens
            .OfType<ChallengeProgressTokenEF>()
            .AsTracking()
            .Where(token => token.ProfileId == profileId && token.ChallengeId == challengeId)
            .ToListAsync(cancellationToken);

        var effectivePreviousCount = previousCount;
        if (existingTokens.Count > 0)
        {
            effectivePreviousCount = existingTokens.Min(token => token.PreviousCount);
            earthDb.Tokens.RemoveRange(existingTokens);
        }

        earthDb.Tokens.Add(new ChallengeProgressTokenEF(profileId, challengeId, effectivePreviousCount, currentCount, totalThreshold, category, referenceId));
    }

    internal static ChallengeStateEF EvaluateChallengeState(ChallengeDefinitionEF challenge, Dictionary<Guid, PlayerChallengeProgressEF> progressByChallengeId, Dictionary<Guid, ChallengeDefinitionEF> allChallenges)
    {
        if (progressByChallengeId.TryGetValue(challenge.Id, out var progress) &&
            (progress.IsComplete || progress.CurrentCount >= challenge.TotalThreshold))
        {
            return ChallengeStateEF.Completed;
        }

        if (challenge.PrerequisiteIds is null or [])
        {
            return ChallengeStateEF.Active;
        }

        if (challenge.PrerequisiteLogicalCondition is LogicalConditionEF.And)
        {
            foreach (var prereqId in challenge.PrerequisiteIds)
            {
                if (!progressByChallengeId.TryGetValue(prereqId, out var prereqProgress) ||
                    !(prereqProgress.IsComplete || (allChallenges.TryGetValue(prereqId, out var prereqDef) && prereqProgress.CurrentCount >= prereqDef.TotalThreshold)))
                {
                    return ChallengeStateEF.Locked;
                }
            }

            return ChallengeStateEF.Active;
        }
        else // Or
        {
            foreach (var prereqId in challenge.PrerequisiteIds)
            {
                if (progressByChallengeId.TryGetValue(prereqId, out var prereqProgress) &&
                    (prereqProgress.IsComplete || (allChallenges.TryGetValue(prereqId, out var prereqDef) && prereqProgress.CurrentCount >= prereqDef.TotalThreshold)))
                {
                    return ChallengeStateEF.Active;
                }
            }

            return ChallengeStateEF.Locked;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cacheLock.Dispose();

        if (_subscriber is not null)
        {
            await _subscriber.DisposeAsync();
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Error in challenges event bus subscriber")]
    private static partial void LogSubscriberError(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Received challenges_data_updated event. Invalidating challenge cache.")]
    private static partial void LogChallengesDataUpdated(ILogger logger);
}
