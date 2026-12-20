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

internal sealed partial class SeasonService : IDisposable
{
    internal sealed record CachedSeason(
        SeasonEF Season,
        List<ChallengeDefinitionEF> Challenges
    );

    private readonly ObjectStoreClient _objectStore;
    private readonly StaticDataProvider _staticData;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SeasonService> _logger;

    private CachedSeason? _cachedSeason;
    private readonly SemaphoreSlim _seasonLock = new(1, 1);
    private Subscriber? _subscriber;

    public SeasonService(ObjectStoreClient objectStore, StaticDataProvider staticData, TimeProvider timeProvider, ILogger<SeasonService> logger)
    {
        _objectStore = objectStore;
        _staticData = staticData;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task InitializeAsync(EventBusClient eventBusClient)
        => _subscriber = await eventBusClient.AddSubscriberAsync(
            "seasons",
            HandleEvent,
            exception =>
            {
                if (exception is not null)
                {
                    LogSubscriberError(_logger, exception);
                }

                return Task.CompletedTask;
            });

    private Task HandleEvent(SubscriberEvent ev, CancellationToken cancellationToken)
    {
        if (ev.Type is "seasons_data_updated")
        {
            LogSeasonsDataUpdated(_logger);
            _cachedSeason = null;
        }

        return Task.CompletedTask;
    }

    private async Task<CachedSeason?> GetActiveSeasonAsync(EarthDbContext earthDb, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var cached = _cachedSeason;
        if (cached is not null)
        {
            if (cached.Season.EndDate is { } cachedEnd && cachedEnd <= now)
            {
                await DeactivateExpiredSeasonsAsync(earthDb, now, cancellationToken);
                _cachedSeason = null;
                return null;
            }

            return cached;
        }

        await _seasonLock.WaitAsync(cancellationToken);

        try
        {
            if (_cachedSeason is not null)
            {
                if (_cachedSeason.Season.EndDate is { } cachedEnd && cachedEnd <= now)
                {
                    await DeactivateExpiredSeasonsAsync(earthDb, now, cancellationToken);
                    _cachedSeason = null;
                    return null;
                }

                return _cachedSeason;
            }

            await DeactivateExpiredSeasonsAsync(earthDb, now, cancellationToken);

            var season = await earthDb.Seasons
                .AsNoTracking()
                .Include(season => season.Challenges)
                .FirstOrDefaultAsync(s => s.IsActive, cancellationToken);

            if (season is not null)
            {
                _cachedSeason = new CachedSeason(season, [.. season.Challenges.OrderBy(c => c.Order)]);
            }

            return _cachedSeason;
        }
        finally
        {
            _seasonLock.Release();
        }
    }

    private static Task<int> DeactivateExpiredSeasonsAsync(EarthDbContext earthDb, DateTimeOffset now, CancellationToken cancellationToken)
        => earthDb.Seasons
            .Where(season => season.IsActive && season.EndDate != null && season.EndDate <= now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(season => season.IsActive, false)
                    .SetProperty(season => season.StartDate, (DateTimeOffset?)null)
                    .SetProperty(season => season.EndDate, (DateTimeOffset?)null),
                cancellationToken);

    public async Task<(PlayerSeasonProgressEF? SeasonProgress, bool TokensChanged)> EnsureSeasonStartTokensAsync(EarthDbContext earthDb, Guid profileId, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var activeSeason = await GetActiveSeasonAsync(earthDb, cancellationToken);

        if (activeSeason is null)
        {
            var deletedStaleNotifications = await earthDb.Tokens
                .OfType<NewSeasonNotificationTokenEF>()
                .Where(token => token.ProfileId == profileId)
                .ExecuteDeleteAsync(cancellationToken);

            if (deletedStaleNotifications > 0)
            {
                results.Tokens();
                return (null, true);
            }

            return (null, false);
        }

        var activeSeasonId = activeSeason.Season.Id;
        var tokensChanged = false;

        var deletedOldNotifications = await earthDb.Tokens
            .OfType<NewSeasonNotificationTokenEF>()
            .Where(token => token.ProfileId == profileId && token.SeasonId != activeSeasonId)
            .ExecuteDeleteAsync(cancellationToken);

        if (deletedOldNotifications > 0)
        {
            tokensChanged = true;
        }

        var deletedOldFtueTokens = await earthDb.Tokens
            .OfType<FTUESeasonsTokenEF>()
            .Where(token => token.ProfileId == profileId && token.SeasonId != activeSeasonId)
            .ExecuteDeleteAsync(cancellationToken);

        List<TokenEF> addedTokens = [];
        var addedFtueToken = false;
        if (deletedOldFtueTokens > 0)
        {
            var replacementFtueToken = new FTUESeasonsTokenEF(profileId, activeSeasonId);
            earthDb.Tokens.Add(replacementFtueToken);
            addedTokens.Add(replacementFtueToken);
            addedFtueToken = true;
            tokensChanged = true;
        }

        var seasonProgress = await earthDb.PlayerSeasonProgresses
            .AsTracking()
            .FirstOrDefaultAsync(progress => progress.ProfileId == profileId && progress.SeasonId == activeSeasonId, cancellationToken);

        if (seasonProgress is null)
        {
            var hasEverSeenSeasons = await earthDb.PlayerSeasonProgresses
                .AnyAsync(progress => progress.ProfileId == profileId, cancellationToken);

            var newProgress = new PlayerSeasonProgressEF()
            {
                ProfileId = profileId,
                SeasonId = activeSeasonId,
                StartedAt = _timeProvider.GetUtcNow(),
                ActiveSeasonChallengeId = null,
                IsCompleted = false,
            };

            earthDb.PlayerSeasonProgresses.Add(newProgress);

            if (!hasEverSeenSeasons && !addedFtueToken)
            {
                var ftueToken = new FTUESeasonsTokenEF(profileId, activeSeasonId);
                earthDb.Tokens.Add(ftueToken);
                addedTokens.Add(ftueToken);
            }

            var notificationToken = new NewSeasonNotificationTokenEF(profileId, activeSeasonId);
            earthDb.Tokens.Add(notificationToken);
            addedTokens.Add(notificationToken);

            try
            {
                await earthDb.SaveChangesAsync(cancellationToken);
                seasonProgress = newProgress;
                tokensChanged = true;
            }
            catch (DbUpdateException)
            {
                earthDb.Entry(newProgress).State = EntityState.Detached;

                foreach (var addedToken in addedTokens)
                {
                    earthDb.Entry(addedToken).State = EntityState.Detached;
                }

                seasonProgress = await earthDb.PlayerSeasonProgresses
                    .AsTracking()
                    .FirstOrDefaultAsync(progress => progress.ProfileId == profileId && progress.SeasonId == activeSeasonId, cancellationToken);
            }
        }
        else if (addedFtueToken)
        {
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        if (tokensChanged)
        {
            results.Tokens();
        }

        return (seasonProgress, tokensChanged);
    }

    public async Task<(Guid ActiveSeasonChallengeId, bool HasUpdates, List<Guid> NewlyUnlockedJournalItems)> AppendSeasonChallengeRecordsAsync(EarthDbContext earthDb, Guid profileId, Dictionary<Guid, ChallengeRecord> challengeRecords, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        List<Guid> newlyUnlockedJournalItems = [];
        var activeSeason = await GetActiveSeasonAsync(earthDb, cancellationToken);
        var (seasonProgress, tokensChanged) = await EnsureSeasonStartTokensAsync(earthDb, profileId, results, cancellationToken);

        if (activeSeason is null || seasonProgress is null)
        {
            AppendNoActiveSeasonFallbackRecords(challengeRecords);
            return (Guid.Empty, tokensChanged, newlyUnlockedJournalItems);
        }

        var hasUpdates = tokensChanged;
        var challengeIds = activeSeason.Challenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsTracking()
            .Where(progress => progress.ProfileId == profileId && challengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(progress => progress.ChallengeId, cancellationToken);

        var challengeDefs = activeSeason.Challenges.ToDictionary(challenge => challenge.Id);

        var now = _timeProvider.GetUtcNow();
        var capstoneCompleted = await CompleteCapstoneIfEligibleAsync(
            earthDb,
            activeSeason,
            profileId,
            progressByChallengeId,
            challengeDefs,
            seasonProgress,
            results,
            now,
            newlyUnlockedJournalItems,
            cancellationToken);

        if (capstoneCompleted)
        {
            results.Tokens();
            results.Challenges();
            hasUpdates = true;
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        var category = $"season_{activeSeason.Season.SeasonNumber}";
        var endTimeUtc = TimeFormatter.FormatTime(activeSeason.Season.EndDate!.Value);
        var groupId = activeSeason.Season.Id.ToString();

        // The client expects exactly 2 exclusive rewards in #exclusive_rewards_grid (2x1 grid)
        // Challenges with clientProperties["rewardSparkles"] == "true" are populated into exclusiveRewards.
        // The first exclusive reward is the intermediate milestone (e.g. Persona item),
        // and the second exclusive reward is the capstone / super prize milestone.
        var (milestoneChallenge, capstoneChallenge) = GetMilestoneAndCapstone(activeSeason.Challenges);

        HashSet<Guid> sparkleChallengeIds = [];
        if (milestoneChallenge is not null)
        {
            sparkleChallengeIds.Add(milestoneChallenge.Id);
        }

        if (capstoneChallenge is not null)
        {
            sparkleChallengeIds.Add(capstoneChallenge.Id);
        }

        var hasOrderZeroSeasonChallenge = false;
        foreach (var challenge in activeSeason.Challenges)
        {
            progressByChallengeId.TryGetValue(challenge.Id, out var progress);
            var state = ChallengeService.EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
            var currentCount = progress?.CurrentCount ?? 0;
            var isComplete = state is ChallengeStateEF.Completed;
            var isFinal = challenge.IsFinalSeasonChallenge || challenge.ObjectiveType is ObjectiveTypeEF.SeasonCapstone;
            var clientProperties = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["isFinalSeasonChallenge"] = isFinal ? "1" : "0",
            };

            if (sparkleChallengeIds.Contains(challenge.Id))
            {
                clientProperties["rewardSparkles"] = "true";
            }

            var slot1Id = GetSeasonSlotGuid(activeSeason.Season.Id, 1);
            var slot2Id = GetSeasonSlotGuid(activeSeason.Season.Id, 2);

            var defaultParentAnchorId = milestoneChallenge is not null && challenge.Order <= milestoneChallenge.Order
                ? slot1Id
                : slot2Id;

            if (challenge.Order is 0)
            {
                hasOrderZeroSeasonChallenge = true;
            }

            challengeRecords[challenge.Id] = new ChallengeRecord(
                challenge.Id.ToString(),
                (challenge.ParentId ?? defaultParentAnchorId).ToString(),
                groupId,
                ChallengeDuration.Season,
                ChallengeType.Regular,
                category,
                null,
                challenge.Order,
                endTimeUtc,
                ChallengeState.FromDb(state),
                isComplete,
                ChallengeService.ComputePercentComplete(currentCount, challenge.TotalThreshold),
                currentCount,
                challenge.TotalThreshold,
                [.. challenge.PrerequisiteIds.Select(id => id.ToString())],
                Types.Challenges.LogicalCondition.FromDb(challenge.PrerequisiteLogicalCondition),
                Rewards.FromDBRewardsModel(challenge.Rewards).ToApiResponse(),
                clientProperties
            );
        }

        if (!hasOrderZeroSeasonChallenge)
        {
            var slot0Id = activeSeason.Season.Id;
            var slot1Id = GetSeasonSlotGuid(activeSeason.Season.Id, 1);
            var slot2Id = GetSeasonSlotGuid(activeSeason.Season.Id, 2);

            var isPath1Complete = milestoneChallenge is not null
                && progressByChallengeId.TryGetValue(milestoneChallenge.Id, out var milestoneProgress)
                && milestoneProgress.IsComplete;

            var emptyRewards = new Rewards().ToApiResponse();

            var slot0Rewards = activeSeason.Season.ExclusiveRewards is not null
                ? Rewards.FromDBRewardsModel(activeSeason.Season.ExclusiveRewards).ToApiResponse()
                : (capstoneChallenge is not null
                    ? Rewards.FromDBRewardsModel(capstoneChallenge.Rewards).ToApiResponse()
                    : emptyRewards);

            var clientProperties = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["isFinalSeasonChallenge"] = "0"
            };

            // Slot 0: Root anchor
            challengeRecords[slot0Id] = new ChallengeRecord(
                slot0Id.ToString(),
                null,
                groupId,
                ChallengeDuration.Season,
                ChallengeType.Regular,
                category,
                null,
                0,
                endTimeUtc,
                seasonProgress.IsCompleted ? ChallengeState.Completed : ChallengeState.Active,
                seasonProgress.IsCompleted,
                seasonProgress.IsCompleted ? 100 : 0,
                seasonProgress.IsCompleted ? 1 : 0,
                1,
                [],
                Types.Challenges.LogicalCondition.And,
                slot0Rewards,
                clientProperties
            );

            // Slot 1: Intermediate milestone anchor
            challengeRecords[slot1Id] = new ChallengeRecord(
                slot1Id.ToString(),
                slot0Id.ToString(),
                groupId,
                ChallengeDuration.Season,
                ChallengeType.Regular,
                category,
                null,
                0,
                endTimeUtc,
                isPath1Complete ? ChallengeState.Completed : ChallengeState.Active,
                isPath1Complete,
                isPath1Complete ? 100 : 0,
                isPath1Complete ? 1 : 0,
                1,
                [],
                Types.Challenges.LogicalCondition.And,
                emptyRewards,
                clientProperties
            );

            // Slot 2: Capstone milestone anchor
            var slot2State = seasonProgress.IsCompleted
                ? ChallengeState.Completed
                : (isPath1Complete ? ChallengeState.Active : ChallengeState.Locked);

            challengeRecords[slot2Id] = new ChallengeRecord(
                slot2Id.ToString(),
                slot0Id.ToString(),
                groupId,
                ChallengeDuration.Season,
                ChallengeType.Regular,
                category,
                null,
                0,
                endTimeUtc,
                slot2State,
                seasonProgress.IsCompleted,
                seasonProgress.IsCompleted ? 100 : 0,
                seasonProgress.IsCompleted ? 1 : 0,
                1,
                [slot1Id.ToString()],
                Types.Challenges.LogicalCondition.And,
                emptyRewards,
                clientProperties
            );
        }

        return (seasonProgress.ActiveSeasonChallengeId ?? Guid.Empty, hasUpdates, newlyUnlockedJournalItems);
    }

    private static readonly Guid FallbackSeasonChallenge1Id = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid FallbackSeasonChallenge2Id = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid FallbackSeasonPersonaItem1Id = Guid.Parse("230f5996-04b2-4f0e-83e5-4056c7f1d946");
    private static readonly Guid FallbackSeasonPersonaItem2Id = Guid.Parse("d7725840-4376-44fc-9220-585f45775371");

    private void AppendNoActiveSeasonFallbackRecords(Dictionary<Guid, ChallengeRecord> challengeRecords)
    {
        // Stub required for the client's journal screen to load properly when no season is active.
        var endTimeUtc = TimeFormatter.FormatTime(_timeProvider.GetUtcNow().AddDays(1));
        var groupId = FallbackSeasonChallenge1Id.ToString();

        challengeRecords[FallbackSeasonChallenge1Id] = new ChallengeRecord(
            FallbackSeasonChallenge1Id.ToString(),
            null,
            groupId,
            ChallengeDuration.Season,
            ChallengeType.Regular,
            "season_1",
            null,
            0,
            endTimeUtc,
            ChallengeState.Locked,
            false,
            0,
            0,
            1,
            [],
            Types.Challenges.LogicalCondition.And,
            new Types.Common.Rewards(null, null, null, [], [], [], [FallbackSeasonPersonaItem1Id], []),
            [with(StringComparer.Ordinal)]
        );

        challengeRecords[FallbackSeasonChallenge2Id] = new ChallengeRecord(
            FallbackSeasonChallenge2Id.ToString(),
            null,
            groupId,
            ChallengeDuration.Season,
            ChallengeType.Regular,
            "season_1",
            null,
            0,
            endTimeUtc,
            ChallengeState.Locked,
            false,
            0,
            0,
            1,
            [],
            Types.Challenges.LogicalCondition.And,
            new Types.Common.Rewards(null, null, null, [], [], [], [FallbackSeasonPersonaItem2Id], []),
            [with(StringComparer.Ordinal)]
        );
    }

    public async Task<(bool Success, List<Guid> NewlyUnlockedJournalItems)> SetActiveSeasonChallengeAsync(EarthDbContext earthDb, Guid profileId, Guid challengeId, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        List<Guid> newlyUnlockedJournalItems = [];
        var activeSeason = await GetActiveSeasonAsync(earthDb, cancellationToken);
        if (activeSeason is null)
        {
            return (false, newlyUnlockedJournalItems);
        }

        if (challengeId != Guid.Empty && !activeSeason.Challenges.Any(challenge => challenge.Id == challengeId))
        {
            return (false, newlyUnlockedJournalItems);
        }

        var seasonProgress = await earthDb.PlayerSeasonProgresses
            .AsTracking()
            .FirstOrDefaultAsync(progress => progress.ProfileId == profileId && progress.SeasonId == activeSeason.Season.Id, cancellationToken);

        var isFirstSelection = false;
        if (seasonProgress is null)
        {
            isFirstSelection = true;
            seasonProgress = new PlayerSeasonProgressEF
            {
                ProfileId = profileId,
                SeasonId = activeSeason.Season.Id,
                StartedAt = _timeProvider.GetUtcNow(),
                ActiveSeasonChallengeId = challengeId == Guid.Empty ? null : challengeId,
                IsCompleted = false,
            };

            earthDb.PlayerSeasonProgresses.Add(seasonProgress);
        }
        else
        {
            if (seasonProgress.ActiveSeasonChallengeId is null && challengeId != Guid.Empty)
            {
                isFirstSelection = true;
            }

            seasonProgress.ActiveSeasonChallengeId = challengeId == Guid.Empty ? null : challengeId;
        }

        if (isFirstSelection && challengeId != Guid.Empty)
        {
            var alreadyHadOOBE = await earthDb.Tokens
                .OfType<OOBESeasonChallengeSelectedTokenEF>()
                .AnyAsync(token => token.ProfileId == profileId, cancellationToken);

            if (!alreadyHadOOBE)
            {
                await TokenUtils.AddTokenAsync(earthDb, results, new OOBESeasonChallengeSelectedTokenEF(profileId), cancellationToken);
            }
        }

        var challengeIds = activeSeason.Challenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsTracking()
            .Where(progress => progress.ProfileId == profileId && challengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(p => p.ChallengeId, cancellationToken);

        var challengeDefinitions = activeSeason.Challenges.ToDictionary(challenge => challenge.Id);
        var now = _timeProvider.GetUtcNow();

        var capstoneCompleted = await CompleteCapstoneIfEligibleAsync(
            earthDb,
            activeSeason,
            profileId,
            progressByChallengeId,
            challengeDefinitions,
            seasonProgress,
            results,
            now,
            newlyUnlockedJournalItems,
            cancellationToken);

        if (capstoneCompleted)
        {
            results.Tokens();
        }

        results.Challenges();
        await earthDb.SaveChangesAsync(cancellationToken);

        return (true, newlyUnlockedJournalItems);
    }

    public async Task<(bool AnyUpdated, List<Guid> NewlyUnlockedJournalItems)> TrackSeasonObjectiveProgressAsync(EarthDbContext earthDb, Guid profileId, ObjectiveTypeEF objectiveType, Guid? targetId, int amount, string? contextMetadata, ResultsEF.Builder results, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        List<Guid> newlyUnlockedJournalItems = [];
        if (amount <= 0)
        {
            return (false, newlyUnlockedJournalItems);
        }

        var activeSeason = await GetActiveSeasonAsync(earthDb, cancellationToken);
        if (activeSeason is null)
        {
            return (false, newlyUnlockedJournalItems);
        }

        var seasonProgress = await earthDb.PlayerSeasonProgresses
            .AsTracking()
            .FirstOrDefaultAsync(progress => progress.ProfileId == profileId && progress.SeasonId == activeSeason.Season.Id, cancellationToken);

        if (seasonProgress is null || seasonProgress.ActiveSeasonChallengeId is null || seasonProgress.ActiveSeasonChallengeId == Guid.Empty)
        {
            return (false, newlyUnlockedJournalItems);
        }

        var activeChallengeId = seasonProgress.ActiveSeasonChallengeId.Value;
        var matchingChallenges = activeSeason.Challenges
            .Where(challenge => challenge.Id == activeChallengeId && ChallengeService.MatchesObjective(challenge, objectiveType, targetId, contextMetadata, _staticData.Catalog))
            .ToList();

        if (matchingChallenges.Count is 0)
        {
            return (false, newlyUnlockedJournalItems);
        }

        var challengeIds = activeSeason.Challenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsTracking()
            .Where(progress => progress.ProfileId == profileId && challengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(progress => progress.ChallengeId, cancellationToken);

        var challengeDefs = activeSeason.Challenges.ToDictionary(challenge => challenge.Id);
        var (milestoneChallenge, _) = GetMilestoneAndCapstone(activeSeason.Challenges);
        var anyUpdated = false;

        foreach (var challenge in matchingChallenges)
        {
            var state = ChallengeService.EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
            if (state != ChallengeStateEF.Active)
            {
                continue;
            }

            if (!progressByChallengeId.TryGetValue(challenge.Id, out var progress))
            {
                progress = new PlayerChallengeProgressEF
                {
                    ProfileId = profileId,
                    ChallengeId = challenge.Id,
                    CurrentCount = 0,
                    State = ChallengeStateEF.Active,
                    IsComplete = false,
                };

                earthDb.PlayerChallengeProgresses.Add(progress);
                progressByChallengeId[challenge.Id] = progress;
            }

            if (progress.IsComplete)
            {
                continue;
            }

            var previousCount = progress.CurrentCount;
            progress.CurrentCount += amount;
            anyUpdated = true;

            if (progress.CurrentCount >= challenge.TotalThreshold)
            {
                progress.IsComplete = true;
                progress.State = ChallengeStateEF.Completed;
                progress.CompletedAt = now;
                seasonProgress.ActiveSeasonChallengeId = null;

                await ChallengeService.CompleteChallengeCoreAsync(
                    earthDb,
                    profileId,
                    challenge,
                    previousCount,
                    progress.CurrentCount,
                    ChallengeCategoryEF.Season,
                    ChallengeDurationEF.Season,
                    activeSeason.Season.EndDate,
                    challenge.IsFinalSeasonChallenge,
                    results,
                    now,
                    _objectStore,
                    _staticData,
                    newlyUnlockedJournalItems,
                    cancellationToken);

                if (milestoneChallenge is not null && challenge.Id == milestoneChallenge.Id)
                {
                    earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, GetSeasonSlotGuid(activeSeason.Season.Id, 1), activeSeason.Season.EndDate));
                }

                if (challenge.IsFinalSeasonChallenge || challenge.ObjectiveType is ObjectiveTypeEF.SeasonCapstone)
                {
                    seasonProgress.IsCompleted = true;
                    seasonProgress.CompletedAt = now;
                    earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, GetSeasonSlotGuid(activeSeason.Season.Id, 2), activeSeason.Season.EndDate));
                    earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, activeSeason.Season.Id, activeSeason.Season.EndDate));
                }
            }
            else
            {
                await ChallengeService.UpsertChallengeProgressTokenAsync(
                    earthDb,
                    profileId,
                    challenge.Id,
                    previousCount,
                    progress.CurrentCount,
                    challenge.TotalThreshold,
                    ChallengeCategoryEF.Season,
                    referenceId: null,
                    cancellationToken);
            }
        }

        if (anyUpdated)
        {
            await CompleteCapstoneIfEligibleAsync(
                earthDb,
                activeSeason,
                profileId,
                progressByChallengeId,
                challengeDefs,
                seasonProgress,
                results,
                now,
                newlyUnlockedJournalItems,
                cancellationToken);
        }

        return (anyUpdated, newlyUnlockedJournalItems);
    }

    private async Task<bool> CompleteCapstoneIfEligibleAsync(EarthDbContext earthDb, CachedSeason activeSeason, Guid profileId, Dictionary<Guid, PlayerChallengeProgressEF> progressByChallengeId, Dictionary<Guid, ChallengeDefinitionEF> challengeDefs, PlayerSeasonProgressEF? seasonProgress, ResultsEF.Builder results, DateTimeOffset now, List<Guid> newlyUnlockedJournalItems, CancellationToken cancellationToken)
    {
        var capstones = activeSeason.Challenges
            .Where(challenge => challenge.ObjectiveType is ObjectiveTypeEF.SeasonCapstone)
            .ToList();

        if (capstones.Count is 0)
        {
            return false;
        }

        var anyCompleted = false;
        bool completedInPass;
        do
        {
            completedInPass = false;
            foreach (var challenge in capstones)
            {
                if (progressByChallengeId.TryGetValue(challenge.Id, out var existingProgress) && existingProgress.IsComplete)
                {
                    continue;
                }

                var state = ChallengeService.EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
                if (state is not ChallengeStateEF.Active)
                {
                    continue;
                }

                if (!progressByChallengeId.TryGetValue(challenge.Id, out var progress))
                {
                    progress = new PlayerChallengeProgressEF
                    {
                        ProfileId = profileId,
                        ChallengeId = challenge.Id,
                        CurrentCount = 0,
                        State = ChallengeStateEF.Active,
                        IsComplete = false,
                    };

                    earthDb.PlayerChallengeProgresses.Add(progress);
                    progressByChallengeId[challenge.Id] = progress;
                }

                var previousCount = progress.CurrentCount;
                progress.CurrentCount = challenge.TotalThreshold;
                progress.IsComplete = true;
                progress.State = ChallengeStateEF.Completed;
                progress.CompletedAt = now;

                var isFinal = challenge.IsFinalSeasonChallenge || challenge.ObjectiveType is ObjectiveTypeEF.SeasonCapstone;
                await ChallengeService.CompleteChallengeCoreAsync(
                    earthDb,
                    profileId,
                    challenge,
                    previousCount,
                    progress.CurrentCount,
                    ChallengeCategoryEF.Season,
                    ChallengeDurationEF.Season,
                    activeSeason.Season.EndDate,
                    isFinal,
                    results,
                    now,
                    _objectStore,
                    _staticData,
                    newlyUnlockedJournalItems,
                    cancellationToken);

                if (isFinal)
                {
                    if (seasonProgress is not null)
                    {
                        seasonProgress.IsCompleted = true;
                        seasonProgress.CompletedAt = now;
                    }

                    earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, GetSeasonSlotGuid(activeSeason.Season.Id, 2), activeSeason.Season.EndDate));
                    earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, activeSeason.Season.Id, activeSeason.Season.EndDate));
                }

                completedInPass = true;
                anyCompleted = true;
            }
        } while (completedInPass);

        return anyCompleted;
    }

    private static (ChallengeDefinitionEF? Milestone, ChallengeDefinitionEF? Capstone) GetMilestoneAndCapstone(List<ChallengeDefinitionEF> challenges)
    {
        var capstoneChallenge = challenges
            .LastOrDefault(challenge => challenge.IsFinalSeasonChallenge || challenge.ObjectiveType is ObjectiveTypeEF.SeasonCapstone)
            ?? challenges.LastOrDefault();

        var milestoneChallenge = challenges
            .FirstOrDefault(challenge => challenge != capstoneChallenge && challenge.Rewards.PersonaItems.Length > 0)
            ?? (challenges.Count >= 2
                ? challenges[(challenges.Count - 2) / 2]
                : null);

        return (milestoneChallenge, capstoneChallenge);
    }

    internal static Guid GetSeasonSlotGuid(Guid seasonId, byte slotIndex)
    {
        Span<byte> bytes = stackalloc byte[16];
        seasonId.TryWriteBytes(bytes);
        bytes[15] ^= (byte)(0x80 | slotIndex);

        return new Guid(bytes);
    }

    public void Dispose()
        => _seasonLock.Dispose();

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Error in seasons event bus subscriber")]
    private static partial void LogSubscriberError(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Received seasons_data_updated event. Invalidating season cache.")]
    private static partial void LogSeasonsDataUpdated(ILogger logger);
}
