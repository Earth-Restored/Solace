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

internal sealed partial class SeasonChallengeService : IDisposable
{
    private sealed record CachedSeason(
        SeasonEF Season,
        List<ChallengeDefinitionEF> Challenges
    );

    private readonly ObjectStoreClient _objectStore;
    private readonly StaticDataProvider _staticData;
    private readonly ILogger<SeasonChallengeService> _logger;

    private CachedSeason? _cachedSeason;
    private readonly SemaphoreSlim _seasonLock = new(1, 1);
    private Subscriber? _subscriber;

    public SeasonChallengeService(ObjectStoreClient objectStore, StaticDataProvider staticData, ILogger<SeasonChallengeService> logger)
    {
        _objectStore = objectStore;
        _staticData = staticData;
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
        var now = DateTimeOffset.UtcNow;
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
                StartedAt = DateTimeOffset.UtcNow,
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

    public async Task<(ChallengesResponse Response, bool HasUpdates)> GetChallengesResponseAsync(EarthDbContext earthDb, Guid profileId, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var activeSeason = await GetActiveSeasonAsync(earthDb, cancellationToken);
        var (seasonProgress, tokensChanged) = await EnsureSeasonStartTokensAsync(earthDb, profileId, results, cancellationToken);
        if (activeSeason is null || seasonProgress is null)
        {
            return (new ChallengesResponse([], Guid.Empty), tokensChanged);
        }

        var hasUpdates = tokensChanged;
        var challengeIds = activeSeason.Challenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsTracking()
            .Where(progress => progress.ProfileId == profileId && challengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(progress => progress.ChallengeId, cancellationToken);

        var challengeDefs = activeSeason.Challenges.ToDictionary(challenge => challenge.Id);

        var now = DateTimeOffset.UtcNow;
        var capstoneCompleted = await CompleteCapstoneIfEligibleAsync(
            earthDb,
            activeSeason,
            profileId,
            progressByChallengeId,
            challengeDefs,
            seasonProgress,
            results,
            now,
            cancellationToken);

        if (capstoneCompleted)
        {
            results.Tokens();
            results.Challenges();
            hasUpdates = true;
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        var challengeRecords = new Dictionary<Guid, ChallengeRecord>(activeSeason.Challenges.Count);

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

        foreach (var challenge in activeSeason.Challenges)
        {
            progressByChallengeId.TryGetValue(challenge.Id, out var progress);
            var state = EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
            var currentCount = progress?.CurrentCount ?? 0;
            var isComplete = state is ChallengeStateEF.Completed;
            var percentComplete = challenge.TotalThreshold > 0
                ? int.Clamp(currentCount * 100 / challenge.TotalThreshold, 0, 100)
                : 0;

            var isFinal = challenge.IsFinalSeasonChallenge || challenge.ObjectiveType is ObjectiveTypeEF.SeasonCapstone;
            var clientProperties = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["isFinalSeasonChallenge"] = isFinal ? "1" : "0"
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

            var record = new ChallengeRecord(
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
                percentComplete,
                currentCount,
                challenge.TotalThreshold,
                [.. challenge.PrerequisiteIds.Select(id => id.ToString())],
                Types.Challenges.LogicalCondition.FromDb(challenge.PrerequisiteLogicalCondition),
                Rewards.FromDBRewardsModel(challenge.Rewards).ToApiResponse(),
                clientProperties
            );

            challengeRecords[challenge.Id] = record;
        }

        if (!challengeRecords.Values.Any(challenge => challenge.Order == 0))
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

        return (new ChallengesResponse(challengeRecords, seasonProgress.ActiveSeasonChallengeId ?? Guid.Empty), hasUpdates);
    }

    public async Task<bool> SetActiveSeasonChallengeAsync(EarthDbContext earthDb, Guid profileId, Guid challengeId, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var activeSeason = await GetActiveSeasonAsync(earthDb, cancellationToken);
        if (activeSeason is null)
        {
            return false;
        }

        if (challengeId != Guid.Empty && !activeSeason.Challenges.Any(challenge => challenge.Id == challengeId))
        {
            return false;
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
                StartedAt = DateTimeOffset.UtcNow,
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
        var now = DateTimeOffset.UtcNow;

        var capstoneCompleted = await CompleteCapstoneIfEligibleAsync(
            earthDb,
            activeSeason,
            profileId,
            progressByChallengeId,
            challengeDefinitions,
            seasonProgress,
            results,
            now,
            cancellationToken);

        if (capstoneCompleted)
        {
            results.Tokens();
        }

        results.Challenges();
        await earthDb.SaveChangesAsync(cancellationToken);

        return true;
    }

    public async Task TrackObjectiveProgressAsync(EarthDbContext earthDb, Guid profileId, ObjectiveTypeEF objectiveType, Guid? targetId, int amount, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        if (amount <= 0)
        {
            return;
        }

        var activeSeason = await GetActiveSeasonAsync(earthDb, cancellationToken);
        if (activeSeason is null)
        {
            return;
        }

        var seasonProgress = await earthDb.PlayerSeasonProgresses
            .AsTracking()
            .FirstOrDefaultAsync(progress => progress.ProfileId == profileId && progress.SeasonId == activeSeason.Season.Id, cancellationToken);

        if (seasonProgress is null || seasonProgress.ActiveSeasonChallengeId is null || seasonProgress.ActiveSeasonChallengeId == Guid.Empty)
        {
            return;
        }

        var activeChallengeId = seasonProgress.ActiveSeasonChallengeId.Value;
        var matchingChallenges = activeSeason.Challenges
            .Where(challenge => challenge.Id == activeChallengeId && challenge.ObjectiveType == objectiveType && (challenge.ObjectiveTarget == null || challenge.ObjectiveTarget == targetId))
            .ToList();

        if (matchingChallenges.Count is 0)
        {
            return;
        }

        var challengeIds = activeSeason.Challenges.Select(challenge => challenge.Id).ToHashSet();
        var progressByChallengeId = await earthDb.PlayerChallengeProgresses
            .AsTracking()
            .Where(progress => progress.ProfileId == profileId && challengeIds.Contains(progress.ChallengeId))
            .ToDictionaryAsync(progress => progress.ChallengeId, cancellationToken);

        var challengeDefs = activeSeason.Challenges.ToDictionary(challenge => challenge.Id);
        var (milestoneChallenge, _) = GetMilestoneAndCapstone(activeSeason.Challenges);
        var anyUpdated = false;
        var now = DateTimeOffset.UtcNow;

        foreach (var challenge in matchingChallenges)
        {
            var state = EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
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

                var rewards = Rewards.FromDBRewardsModel(challenge.Rewards);
                await rewards.ToRedeemQueryAsync(earthDb, results, _objectStore, profileId, now, _staticData, cancellationToken);

                await ActivityLogUtils.AddEntryAsync(
                    earthDb,
                    results,
                    profileId,
                    new ChallengeCompletedEntryEF(
                        profileId,
                        now,
                        challenge.Rewards,
                        challenge.Id,
                        ChallengeDurationEF.Season,
                        challenge.Order,
                        challenge.IsFinalSeasonChallenge
                    ),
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

                await UpsertChallengeProgressTokenAsync(earthDb, profileId, challenge.Id, previousCount, progress.CurrentCount, challenge.TotalThreshold, ChallengeCategoryEF.Season, cancellationToken);
                earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, challenge.Id, activeSeason.Season.EndDate));
            }
            else
            {
                await UpsertChallengeProgressTokenAsync(earthDb, profileId, challenge.Id, previousCount, progress.CurrentCount, challenge.TotalThreshold, ChallengeCategoryEF.Season, cancellationToken);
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
                cancellationToken);

            results.Challenges();
            results.Tokens();

            await earthDb.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<bool> CompleteCapstoneIfEligibleAsync(EarthDbContext earthDb, CachedSeason activeSeason, Guid profileId, Dictionary<Guid, PlayerChallengeProgressEF> progressByChallengeId, Dictionary<Guid, ChallengeDefinitionEF> challengeDefs, PlayerSeasonProgressEF? seasonProgress, ResultsEF.Builder results, DateTimeOffset now, CancellationToken cancellationToken)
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

                var state = EvaluateChallengeState(challenge, progressByChallengeId, challengeDefs);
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

                var rewards = Rewards.FromDBRewardsModel(challenge.Rewards);
                await rewards.ToRedeemQueryAsync(earthDb, results, _objectStore, profileId, now, _staticData, cancellationToken);

                await ActivityLogUtils.AddEntryAsync(
                    earthDb,
                    results,
                    profileId,
                    new ChallengeCompletedEntryEF(
                        profileId,
                        now,
                        challenge.Rewards,
                        challenge.Id,
                        ChallengeDurationEF.Season,
                        challenge.Order,
                        challenge.IsFinalSeasonChallenge || challenge.ObjectiveType is ObjectiveTypeEF.SeasonCapstone
                    ),
                    cancellationToken);

                if (challenge.IsFinalSeasonChallenge || challenge.ObjectiveType is ObjectiveTypeEF.SeasonCapstone)
                {
                    if (seasonProgress is not null)
                    {
                        seasonProgress.IsCompleted = true;
                        seasonProgress.CompletedAt = now;
                    }

                    earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, GetSeasonSlotGuid(activeSeason.Season.Id, 2), activeSeason.Season.EndDate));
                    earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, activeSeason.Season.Id, activeSeason.Season.EndDate));
                }

                await UpsertChallengeProgressTokenAsync(earthDb, profileId, challenge.Id, previousCount, progress.CurrentCount, challenge.TotalThreshold, ChallengeCategoryEF.Season, cancellationToken);
                earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, challenge.Id, activeSeason.Season.EndDate));

                completedInPass = true;
                anyCompleted = true;
            }
        } while (completedInPass);

        return anyCompleted;
    }

    private static async Task UpsertChallengeProgressTokenAsync(EarthDbContext earthDb, Guid profileId, Guid challengeId, int previousCount, int currentCount, int totalThreshold, ChallengeCategoryEF category, CancellationToken cancellationToken)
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

        earthDb.Tokens.Add(new ChallengeProgressTokenEF(profileId, challengeId, effectivePreviousCount, currentCount, totalThreshold, category));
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

    private static ChallengeStateEF EvaluateChallengeState(ChallengeDefinitionEF challenge, Dictionary<Guid, PlayerChallengeProgressEF> progressByChallengeId, Dictionary<Guid, ChallengeDefinitionEF> allChallenges)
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

    private static Guid GetSeasonSlotGuid(Guid seasonId, byte slotIndex)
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
