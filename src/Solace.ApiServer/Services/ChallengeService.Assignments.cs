using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Challenges;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;
using Solace.StaticData;
using Rewards = Solace.ApiServer.Utils.Rewards;

namespace Solace.ApiServer.Services;

internal sealed partial class ChallengeService
{
    public const int MaximumPersonalTimedChallenges = 3;
    public const int MaximumPersonalContinuousChallenges = 3;
    public const int CrystalSlotCap = 3;
    public static readonly Guid CommonAdventureCrystalId = Guid.Parse("4f16a053-4929-263a-c91a-29663e29df76");
    public static readonly Guid CharcoalItemId = Guid.Parse("ee36c362-6711-f648-980e-96cc891bec56");

    private List<ChallengeDefinitionEF>? _cachedDailyChallenges;
    private List<ChallengeDefinitionEF>? _cachedTappableChallenges;
    private List<ChallengeDefinitionEF>? _cachedDailyLoginChallenges;

    private bool ResetDailyLoginStreakOnMissedDay => _configuration.GetValue("Challenges:ResetDailyLoginStreakOnMissedDay", defaultValue: true);

    private double TappableChallengeDropChance => _configuration.GetValue("Challenges:TappableChallengeDropChance", defaultValue: 0.2);

    private void InvalidateAssignmentDefinitionCaches()
    {
        _cachedDailyChallenges = null;
        _cachedTappableChallenges = null;
        _cachedDailyLoginChallenges = null;
    }

    private async Task<List<ChallengeDefinitionEF>> GetDailyChallengesAsync(EarthDbContext earthDb, CancellationToken cancellationToken)
        => await GetOrLoadCachedDefinitionsAsync(
            () => _cachedDailyChallenges,
            value => _cachedDailyChallenges = value,
            cancellationToken => earthDb.Challenges
                .AsNoTracking()
                .Where(challenge => challenge.Duration == ChallengeDurationEF.PersonalTimed && challenge.IsEnabled)
                .OrderBy(challenge => challenge.Id)
                .ToListAsync(cancellationToken),
            cancellationToken);

    private async Task<List<ChallengeDefinitionEF>> GetTappableChallengesAsync(EarthDbContext earthDb, CancellationToken cancellationToken)
        => await GetOrLoadCachedDefinitionsAsync(
            () => _cachedTappableChallenges,
            value => _cachedTappableChallenges = value,
            cancellationToken => earthDb.Challenges
                .AsNoTracking()
                .Where(challenge => challenge.Duration == ChallengeDurationEF.PersonalContinuous && challenge.IsEnabled)
                .OrderBy(challenge => challenge.Id)
                .ToListAsync(cancellationToken),
            cancellationToken);

    private async Task<List<ChallengeDefinitionEF>> GetDailyLoginChallengesAsync(EarthDbContext earthDb, CancellationToken cancellationToken)
        => await GetOrLoadCachedDefinitionsAsync(
            () => _cachedDailyLoginChallenges,
            value => _cachedDailyLoginChallenges = value,
            cancellationToken => earthDb.Challenges
                .AsNoTracking()
                .Where(challenge => challenge.Duration == ChallengeDurationEF.SignIn && challenge.IsEnabled)
                .OrderBy(challenge => challenge.Order)
                .ThenBy(challenge => challenge.Id)
                .ToListAsync(cancellationToken),
            cancellationToken);

    public async Task<bool> EnsureDailyAndSignInChallengesAsync(EarthDbContext earthDb, Guid profileId, ResultsEF.Builder results, bool includeSignIn = true, CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var isOobeActive = includeSignIn
            && await earthDb.Profiles
                .AsNoTracking()
                .AnyAsync(profile => profile.Id == profileId && !profile.TutorialCompleted, cancellationToken)
            && await earthDb.Tokens
                .OfType<TutorialTokenEF>()
                .AsNoTracking()
                .AnyAsync(token => token.ProfileId == profileId && TutorialTokenSeeder.LinearOobeKinds.Contains(token.Kind), cancellationToken);

        var dailyChanged = await EnsureActiveDailyChallengesAsync(earthDb, profileId, now, results, cancellationToken);
        var signInChanged = includeSignIn && !isOobeActive && await EnsureDailyLoginProgressAsync(earthDb, profileId, now, results, cancellationToken);
        var prunedTokens = await PruneStaleChallengeTokensAsync(earthDb, profileId, now, results, cancellationToken);

        if (dailyChanged || signInChanged || prunedTokens)
        {
            await earthDb.SaveChangesAsync(cancellationToken);
            return true;
        }

        return false;
    }

    public async Task<bool> GenerateTimedChallengesAsync(EarthDbContext earthDb, Guid profileId, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var dailyChanged = await EnsureActiveDailyChallengesAsync(earthDb, profileId, now, results, cancellationToken);
        var prunedTokens = await PruneStaleChallengeTokensAsync(earthDb, profileId, now, results, cancellationToken);

        if (dailyChanged || prunedTokens)
        {
            await earthDb.SaveChangesAsync(cancellationToken);
            return true;
        }

        return false;
    }

    public static async Task<bool> RemoveContinuousChallengeAsync(EarthDbContext earthDb, Guid profileId, Guid instanceId, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var assignment = await earthDb.PlayerChallengeAssignments
            .AsTracking()
            .FirstOrDefaultAsync(assignment => assignment.ProfileId == profileId && assignment.InstanceId == instanceId && assignment.Duration == ChallengeDurationEF.PersonalContinuous, cancellationToken);

        if (assignment is null)
        {
            return false;
        }

        earthDb.PlayerChallengeAssignments.Remove(assignment);
        await RemoveTokensForChallengesAsync(earthDb, profileId, [instanceId], cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);
        results.Challenges();
        results.Tokens();
        return true;
    }

    public async Task<(Guid InstanceId, Rarity Rarity)?> TryAwardTappableChallengeAsync(EarthDbContext earthDb, Guid profileId, TappablesManager.Tappable.RarityE tappableRarity, DateTimeOffset now, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var dropChance = TappableChallengeDropChance;
        if (dropChance <= 0.0)
        {
            return null;
        }

        var existingAssignments = await earthDb.PlayerChallengeAssignments
            .AsNoTracking()
            .Where(assignement => assignement.ProfileId == profileId && assignement.Duration == ChallengeDurationEF.PersonalContinuous && assignement.ClaimedAt == null)
            .ToListAsync(cancellationToken);

        if (existingAssignments.Count >= MaximumPersonalContinuousChallenges)
        {
            return null;
        }

        if (dropChance < 1.0 && Random.Shared.NextDouble() >= dropChance)
        {
            return null;
        }

        var pool = await GetTappableChallengesAsync(earthDb, cancellationToken);
        if (pool.Count is 0)
        {
            return null;
        }

        var heldDefinitionIds = existingAssignments.Select(assignment => assignment.ChallengeId).ToHashSet();
        var candidates = pool.Where(challenge => !heldDefinitionIds.Contains(challenge.Id)).ToList();
        if (candidates.Count is 0)
        {
            return null;
        }

        var maxRarity = Rarity.FromTappable(tappableRarity).ToDb();
        var rarityFiltered = candidates.Where(challenge => (challenge.Rarity ?? RarityEF.Common) <= maxRarity).ToList();
        if (rarityFiltered.Count > 0)
        {
            candidates = rarityFiltered;
        }

        var chosen = PickWeightedRandom(candidates);
        var nextOrder = existingAssignments.Count > 0 ? existingAssignments.Max(assignment => assignment.Order) + 1 : 0;
        var instanceId = Guid.NewGuid();

        earthDb.PlayerChallengeAssignments.Add(new PlayerChallengeAssignmentEF
        {
            InstanceId = instanceId,
            ProfileId = profileId,
            ChallengeId = chosen.Id,
            ParentInstanceId = null,
            GroupId = Guid.NewGuid(),
            PrerequisiteInstanceIds = [],
            Duration = ChallengeDurationEF.PersonalContinuous,
            Order = nextOrder,
            CurrentCount = 0,
            State = ChallengeStateEF.Active,
            IsComplete = false,
            AssignedAt = now,
            EndTimeUtc = null,
            CompletedAt = null,
            ClaimedAt = null,
        });

        await earthDb.SaveChangesAsync(cancellationToken);
        results.Challenges();

        return (instanceId, Rarity.FromDb(chosen.Rarity ?? RarityEF.Common));
    }

    public async Task OnChallengeCompleteTokenRedeemedAsync(EarthDbContext earthDb, Guid profileId, Guid challengeInstanceId, DateTimeOffset now, ResultsEF.Builder results, CancellationToken cancellationToken = default)
    {
        var assignment = await earthDb.PlayerChallengeAssignments
            .AsTracking()
            .Include(assignment => assignment.Challenge)
            .FirstOrDefaultAsync(assignment => assignment.ProfileId == profileId && assignment.InstanceId == challengeInstanceId, cancellationToken);

        if (assignment is null || assignment.ClaimedAt is not null)
        {
            return;
        }

        assignment.ClaimedAt = now;

        var clampedRewards = await ClampAdventureCrystalRewardsAsync(earthDb, profileId, assignment.Challenge.Rewards, cancellationToken);
        List<Guid> unlockedJournalItems = [];

        var hasAnyReward = clampedRewards.Rubies > 0
            || clampedRewards.ExperiencePoints > 0
            || clampedRewards.Level is not null
            || clampedRewards.Items.Count > 0
            || clampedRewards.Buildplates.Length > 0
            || clampedRewards.PersonaItems.Length > 0;

        if (hasAnyReward)
        {
            await Rewards.FromDBRewardsModel(clampedRewards).ToRedeemQueryAsync(
                earthDb,
                results,
                _objectStore,
                profileId,
                now,
                _staticData,
                challengeService: null,
                newlyUnlockedJournalItemsCollector: unlockedJournalItems,
                cancellationToken: cancellationToken);
        }

        if (assignment.Duration is not ChallengeDurationEF.SignIn || assignment.Order > 0)
        {
            var activityLogEntry = assignment.Duration is ChallengeDurationEF.SignIn
                ? new ChallengeCompletedEntryEF(profileId, now, clampedRewards, assignment.ChallengeId, assignment.Duration, assignment.Order, isFinalSeasonChallenge: false)
                : new ChallengeCompletedEntryEF(profileId, now, clampedRewards, assignment.ChallengeId, assignment.Duration);

            await ActivityLogUtils.AddEntryAsync(earthDb, results, profileId, activityLogEntry, cancellationToken);
            await PlayerStatisticsUtils.IncrementAsync(earthDb, profileId, challengesCompleted: 1, cancellationToken: cancellationToken);
        }

        if (assignment.Duration is ChallengeDurationEF.PersonalContinuous)
        {
            earthDb.PlayerChallengeAssignments.Remove(assignment);
        }

        results.Challenges();
        await earthDb.SaveChangesAsync(cancellationToken);

        if (unlockedJournalItems.Count > 0)
        {
            await TrackObjectiveProgressAsync(earthDb, profileId, ObjectiveTypeEF.JournalItemUnlocked, unlockedJournalItems, results, cancellationToken);
        }
    }

    private async Task<bool> EnsureActiveDailyChallengesAsync(EarthDbContext earthDb, Guid profileId, DateTimeOffset now, ResultsEF.Builder results, CancellationToken cancellationToken)
    {
        var existingDaily = await earthDb.PlayerChallengeAssignments
            .AsTracking()
            .Where(assignment => assignment.ProfileId == profileId && assignment.Duration == ChallengeDurationEF.PersonalTimed)
            .ToListAsync(cancellationToken);

        var expired = existingDaily.Where(assignment => assignment.EndTimeUtc is null || assignment.EndTimeUtc <= now).ToList();
        var active = existingDaily.Where(assignment => assignment.EndTimeUtc is not null && assignment.EndTimeUtc > now).ToList();

        var changed = false;
        HashSet<Guid> previousDefinitionIds = [];

        if (expired.Count > 0)
        {
            foreach (var expiredAssignment in expired)
            {
                previousDefinitionIds.Add(expiredAssignment.ChallengeId);
            }

            await RemoveTokensForChallengesAsync(earthDb, profileId, [.. expired.Select(assignment => assignment.InstanceId)], cancellationToken);
            earthDb.PlayerChallengeAssignments.RemoveRange(expired);
            results.Challenges();
            results.Tokens();
            changed = true;
        }

        if (active.Count > 0)
        {
            return changed;
        }

        var pool = await GetDailyChallengesAsync(earthDb, cancellationToken);
        if (pool.Count is 0)
        {
            return changed;
        }

        var selected = PickDistinctWeightedRandom(pool, MaximumPersonalTimedChallenges, previousDefinitionIds);
        if (selected.Count is 0)
        {
            return changed;
        }

        var batchId = Guid.NewGuid();
        var endTimeUtc = NextUtcMidnight(now);

        for (var i = 0; i < selected.Count; i++)
        {
            var definition = selected[i];
            earthDb.PlayerChallengeAssignments.Add(new PlayerChallengeAssignmentEF
            {
                InstanceId = Guid.NewGuid(),
                ProfileId = profileId,
                ChallengeId = definition.Id,
                ParentInstanceId = null,
                GroupId = batchId,
                PrerequisiteInstanceIds = [],
                Duration = ChallengeDurationEF.PersonalTimed,
                Order = i,
                CurrentCount = 0,
                State = ChallengeStateEF.Active,
                IsComplete = false,
                AssignedAt = now,
                EndTimeUtc = endTimeUtc,
                CompletedAt = null,
                ClaimedAt = null,
            });
        }

        results.Challenges();
        return true;
    }

    private async Task<bool> EnsureDailyLoginProgressAsync(EarthDbContext earthDb, Guid profileId, DateTimeOffset now, ResultsEF.Builder results, CancellationToken cancellationToken)
    {
        var signInDefinitions = await GetDailyLoginChallengesAsync(earthDb, cancellationToken);
        var rootDef = signInDefinitions.FirstOrDefault(challenge => challenge.Order == 0);
        var dayDefinitionss = signInDefinitions.Where(challenge => challenge.Order is >= 1 and <= 7).OrderBy(challenge => challenge.Order).ToList();
        if (rootDef is null || dayDefinitionss.Count is not 7)
        {
            return false;
        }

        var todayUtc = DateOnly.FromDateTime(now.UtcDateTime);
        var loginState = await earthDb.PlayerDailyLoginStates
            .AsTracking()
            .FirstOrDefaultAsync(dailyLoginState => dailyLoginState.ProfileId == profileId, cancellationToken);

        if (loginState is not null && loginState.LastLoginDateUtc is { } lastLogin && todayUtc <= lastLogin)
        {
            return false;
        }

        var shouldStartNewCycle = loginState is null
            || loginState.CurrentDay >= 7
            || (ResetDailyLoginStreakOnMissedDay && loginState.LastLoginDateUtc is { } lastDate && todayUtc > lastDate.AddDays(1));

        if (shouldStartNewCycle)
        {
            var oldAssignments = await earthDb.PlayerChallengeAssignments
                .AsTracking()
                .Where(assignment => assignment.ProfileId == profileId && assignment.Duration == ChallengeDurationEF.SignIn)
                .ToListAsync(cancellationToken);

            if (oldAssignments.Count > 0)
            {
                await RemoveTokensForChallengesAsync(earthDb, profileId, [.. oldAssignments.Select(assignment => assignment.InstanceId)], cancellationToken);
                earthDb.PlayerChallengeAssignments.RemoveRange(oldAssignments);
            }

            var cycleId = Guid.NewGuid();
            var rootInstanceId = Guid.NewGuid();

            earthDb.PlayerChallengeAssignments.Add(new PlayerChallengeAssignmentEF
            {
                InstanceId = rootInstanceId,
                ProfileId = profileId,
                ChallengeId = rootDef.Id,
                ParentInstanceId = null,
                GroupId = cycleId,
                PrerequisiteInstanceIds = [],
                Duration = ChallengeDurationEF.SignIn,
                Order = 0,
                CurrentCount = 1,
                State = ChallengeStateEF.Active,
                IsComplete = false,
                AssignedAt = now,
                EndTimeUtc = null,
                CompletedAt = null,
                ClaimedAt = null,
            });

            Guid? previousDayInstanceId = null;
            Guid? day1InstanceId = null;

            for (var i = 0; i < dayDefinitionss.Count; i++)
            {
                var dayDefinition = dayDefinitionss[i];
                var dayInstanceId = Guid.NewGuid();
                var isDay1 = dayDefinition.Order is 1;
                if (isDay1)
                {
                    day1InstanceId = dayInstanceId;
                }

                earthDb.PlayerChallengeAssignments.Add(new PlayerChallengeAssignmentEF
                {
                    InstanceId = dayInstanceId,
                    ProfileId = profileId,
                    ChallengeId = dayDefinition.Id,
                    ParentInstanceId = rootInstanceId,
                    GroupId = cycleId,
                    PrerequisiteInstanceIds = previousDayInstanceId is { } prevId ? [prevId] : [],
                    Duration = ChallengeDurationEF.SignIn,
                    Order = dayDefinition.Order,
                    CurrentCount = isDay1 ? 1 : 0,
                    State = isDay1 ? ChallengeStateEF.Completed : ChallengeStateEF.Locked,
                    IsComplete = isDay1,
                    AssignedAt = now,
                    EndTimeUtc = null,
                    CompletedAt = isDay1 ? now : null,
                    ClaimedAt = null,
                });

                previousDayInstanceId = dayInstanceId;
            }

            if (loginState is null)
            {
                earthDb.PlayerDailyLoginStates.Add(new PlayerDailyLoginStateEF
                {
                    ProfileId = profileId,
                    CurrentCycleId = cycleId,
                    RootInstanceId = rootInstanceId,
                    CurrentDay = 1,
                    LastLoginDateUtc = todayUtc,
                });
            }
            else
            {
                loginState.CurrentCycleId = cycleId;
                loginState.RootInstanceId = rootInstanceId;
                loginState.CurrentDay = 1;
                loginState.LastLoginDateUtc = todayUtc;
            }

            if (day1InstanceId is { } d1Id)
            {
                earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, d1Id, expirationTime: null));
            }

            results.Challenges();
            results.Tokens();
            return true;
        }
        else
        {
            var nextDay = int.Min(loginState!.CurrentDay + 1, 7);
            loginState.CurrentDay = nextDay;
            loginState.LastLoginDateUtc = todayUtc;

            var cycleAssignments = await earthDb.PlayerChallengeAssignments
                .AsTracking()
                .Where(assignment => assignment.ProfileId == profileId && assignment.Duration == ChallengeDurationEF.SignIn && assignment.GroupId == loginState.CurrentCycleId)
                .ToListAsync(cancellationToken);

            var rootAssignment = cycleAssignments.FirstOrDefault(assignment => assignment.Order == 0);
            var dayAssignment = cycleAssignments.FirstOrDefault(assignment => assignment.Order == nextDay);

            if (dayAssignment is not null && !dayAssignment.IsComplete)
            {
                dayAssignment.CurrentCount = 1;
                dayAssignment.State = ChallengeStateEF.Completed;
                dayAssignment.IsComplete = true;
                dayAssignment.CompletedAt = now;

                earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, dayAssignment.InstanceId, expirationTime: null));
            }

            if (rootAssignment is not null)
            {
                rootAssignment.CurrentCount = nextDay;
                if (nextDay >= 7 && !rootAssignment.IsComplete)
                {
                    rootAssignment.State = ChallengeStateEF.Completed;
                    rootAssignment.IsComplete = true;
                    rootAssignment.CompletedAt = now;

                    earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, rootAssignment.InstanceId, expirationTime: null));
                }
            }

            results.Challenges();
            results.Tokens();
            return true;
        }
    }

    private static async Task<bool> PruneStaleChallengeTokensAsync(EarthDbContext earthDb, Guid profileId, DateTimeOffset now, ResultsEF.Builder results, CancellationToken cancellationToken)
    {
        var completeTokens = await earthDb.Tokens
            .OfType<ChallengeCompleteTokenEF>()
            .AsTracking()
            .Where(token => token.ProfileId == profileId)
            .ToListAsync(cancellationToken);

        if (completeTokens.Count is 0)
        {
            return false;
        }

        var validAssignmentIds = await earthDb.PlayerChallengeAssignments
            .AsNoTracking()
            .Where(assignment => assignment.ProfileId == profileId)
            .Select(assignment => assignment.InstanceId)
            .ToHashSetAsync(cancellationToken);

        foreach (var entry in earthDb.ChangeTracker.Entries<PlayerChallengeAssignmentEF>())
        {
            if (entry.Entity.ProfileId != profileId)
            {
                continue;
            }

            if (entry.State is EntityState.Added)
            {
                validAssignmentIds.Add(entry.Entity.InstanceId);
            }
            else if (entry.State is EntityState.Deleted)
            {
                validAssignmentIds.Remove(entry.Entity.InstanceId);
            }
        }

        var tokenChallengeIds = completeTokens.Select(token => token.ChallengeId).Distinct().ToList();
        var validStaticDefIds = (await earthDb.Challenges
            .AsNoTracking()
            .Where(challenge => tokenChallengeIds.Contains(challenge.Id) && (challenge.SeasonId != null || challenge.Type == ChallengeTypeEF.Journal || challenge.Duration == ChallengeDurationEF.OOBE))
            .Select(challenge => challenge.Id)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        var activeSeasonIds = await earthDb.Seasons
            .AsNoTracking()
            .Where(season => season.IsActive)
            .Select(season => season.Id)
            .ToListAsync(cancellationToken);

        foreach (var seasonId in activeSeasonIds)
        {
            validStaticDefIds.Add(seasonId);
            validStaticDefIds.Add(SeasonService.GetSeasonSlotGuid(seasonId, 0));
            validStaticDefIds.Add(SeasonService.GetSeasonSlotGuid(seasonId, 1));
            validStaticDefIds.Add(SeasonService.GetSeasonSlotGuid(seasonId, 2));
        }

        var staleTokens = completeTokens
            .Where(token => (token.ExpirationTime.HasValue && token.ExpirationTime.Value <= now)
                || (!validAssignmentIds.Contains(token.ChallengeId) && !validStaticDefIds.Contains(token.ChallengeId)))
            .ToList();

        if (staleTokens.Count is 0)
        {
            return false;
        }

        earthDb.Tokens.RemoveRange(staleTokens);
        results.Tokens();
        return true;
    }

    private async Task<bool> AppendAssignmentChallengeRecordsAsync(EarthDbContext earthDb, Guid profileId, Dictionary<Guid, ChallengeRecord> challengeRecords, ResultsEF.Builder results, CancellationToken cancellationToken)
    {
        var anyUpdated = await EnsureDailyAndSignInChallengesAsync(earthDb, profileId, results, includeSignIn: true, cancellationToken: cancellationToken);
        var now = _timeProvider.GetUtcNow();

        var assignments = await earthDb.PlayerChallengeAssignments
            .AsNoTracking()
            .Include(assignment => assignment.Challenge)
            .Where(assignment => assignment.ProfileId == profileId)
            .OrderBy(assignment => assignment.Duration)
            .ThenBy(assignment => assignment.Order)
            .ToListAsync(cancellationToken);

        foreach (var assignment in assignments)
        {
            if (assignment.Duration is ChallengeDurationEF.PersonalTimed && (assignment.EndTimeUtc is null || assignment.EndTimeUtc <= now))
            {
                continue;
            }

            if (assignment.Duration is ChallengeDurationEF.PersonalContinuous && assignment.ClaimedAt is not null)
            {
                continue;
            }

            var definition = assignment.Challenge;
            var category = assignment.Duration switch
            {
                ChallengeDurationEF.SignIn => "daily_login",
                _ => string.IsNullOrWhiteSpace(definition.CategoryKey) ? "collection" : definition.CategoryKey,
            };

            Rarity? rarity = assignment.Duration is ChallengeDurationEF.PersonalContinuous
                ? Rarity.FromDb(definition.Rarity ?? RarityEF.Common)
                : null;

            var endTimeUtc = assignment.Duration is ChallengeDurationEF.PersonalTimed && assignment.EndTimeUtc.HasValue
                ? TimeFormatter.FormatTime(assignment.EndTimeUtc.Value)
                : null;

            challengeRecords[assignment.InstanceId] = new ChallengeRecord(
                assignment.ChallengeId.ToString(),
                assignment.ParentInstanceId?.ToString(),
                assignment.GroupId.ToString(),
                ChallengeDuration.FromDb(assignment.Duration),
                ChallengeType.Regular,
                category,
                rarity,
                assignment.Order,
                endTimeUtc,
                ChallengeState.FromDb(assignment.State),
                assignment.IsComplete,
                ComputePercentComplete(assignment.CurrentCount, definition.TotalThreshold, zeroThresholdFallback: 100),
                assignment.CurrentCount,
                definition.TotalThreshold,
                [.. assignment.PrerequisiteInstanceIds.Select(id => id.ToString())],
                Types.Challenges.LogicalCondition.And,
                Rewards.FromDBRewardsModel(definition.Rewards).ToApiResponse(),
                [with(StringComparer.Ordinal)]
            );
        }

        return anyUpdated;
    }

    private async Task<bool> TrackAssignmentObjectiveProgressAsync(EarthDbContext earthDb, Guid profileId, ObjectiveTypeEF objectiveType, IReadOnlyCollection<Guid> targetIds, int amountPerTarget, string? contextMetadata, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var activeAssignments = await earthDb.PlayerChallengeAssignments
            .AsTracking()
            .Include(assignment => assignment.Challenge)
            .Where(assignment => assignment.ProfileId == profileId
                && !assignment.IsComplete
                && assignment.ClaimedAt == null
                && (assignment.Duration == ChallengeDurationEF.PersonalTimed || assignment.Duration == ChallengeDurationEF.PersonalContinuous)
                && assignment.Challenge.ObjectiveType == objectiveType)
            .ToListAsync(cancellationToken);

        if (activeAssignments.Count is 0)
        {
            return false;
        }

        var anyUpdated = false;

        foreach (var assignment in activeAssignments)
        {
            if (assignment.Duration is ChallengeDurationEF.PersonalTimed && (assignment.EndTimeUtc is null || assignment.EndTimeUtc <= now))
            {
                continue;
            }

            var definition = assignment.Challenge;
            var increment = ComputeMatchingIncrement(definition, objectiveType, targetIds, amountPerTarget, contextMetadata);
            if (increment <= 0)
            {
                continue;
            }

            var previousCount = assignment.CurrentCount;
            var newCount = int.Min(previousCount + increment, definition.TotalThreshold);
            if (newCount <= previousCount)
            {
                continue;
            }

            assignment.CurrentCount = newCount;
            anyUpdated = true;

            var progressCategory = assignment.Duration is ChallengeDurationEF.PersonalTimed
                ? ChallengeCategoryEF.Daily
                : ChallengeCategoryEF.Activity;

            await UpsertChallengeProgressTokenAsync(
                earthDb,
                profileId,
                assignment.InstanceId,
                previousCount,
                assignment.CurrentCount,
                definition.TotalThreshold,
                progressCategory,
                referenceId: assignment.ChallengeId,
                cancellationToken);

            if (assignment.CurrentCount >= definition.TotalThreshold)
            {
                assignment.IsComplete = true;
                assignment.State = ChallengeStateEF.Completed;
                assignment.CompletedAt = now;

                earthDb.Tokens.Add(new ChallengeCompleteTokenEF(profileId, assignment.InstanceId, assignment.EndTimeUtc));
            }
        }

        return anyUpdated;
    }

    private int ComputeMatchingIncrement(ChallengeDefinitionEF definition, ObjectiveTypeEF objectiveType, IReadOnlyCollection<Guid> targetIds, int amountPerTarget, string? contextMetadata)
    {
        if (targetIds.Count is 0)
        {
            return MatchesObjective(definition, objectiveType, null, contextMetadata, _staticData.Catalog)
                ? amountPerTarget
                : 0;
        }

        var total = 0;
        foreach (var targetId in targetIds)
        {
            if (MatchesObjective(definition, objectiveType, targetId, contextMetadata, _staticData.Catalog))
            {
                total += amountPerTarget;
            }
        }

        return total;
    }

    internal static bool MatchesObjective(ChallengeDefinitionEF definition, ObjectiveTypeEF objectiveType, Guid? targetId, string? contextMetadata, Catalog catalog)
    {
        if (definition.ObjectiveType != objectiveType)
        {
            return false;
        }

        if (definition.ObjectiveTarget is { } requiredTarget && requiredTarget != targetId)
        {
            return false;
        }

        return MatchesMetadata(definition.ObjectiveMetadata, objectiveType, targetId, contextMetadata, catalog);
    }

    private static bool MatchesMetadata(string? requiredMetadata, ObjectiveTypeEF objectiveType, Guid? targetId, string? contextMetadata, Catalog catalog)
    {
        if (string.IsNullOrWhiteSpace(requiredMetadata))
        {
            return true;
        }

        var filter = requiredMetadata.Trim();

        if (objectiveType is ObjectiveTypeEF.TappableCollected)
        {
            return !string.IsNullOrWhiteSpace(contextMetadata)
                && contextMetadata.Contains(filter, StringComparison.OrdinalIgnoreCase);
        }

        if (objectiveType is ObjectiveTypeEF.SmeltItem && filter.StartsWith("fuel:", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(contextMetadata, filter, StringComparison.OrdinalIgnoreCase);
        }

        if (targetId is { } itemId)
        {
            var item = catalog.ItemsCatalog.GetItem(itemId);
            if (item is not null)
            {
                if (filter.Equals("mob", StringComparison.OrdinalIgnoreCase))
                {
                    return item.Type is Catalog.ItemsCatalogR.ItemType.MOB;
                }

                if (filter.Equals("common_mob", StringComparison.OrdinalIgnoreCase))
                {
                    return item.Type is Catalog.ItemsCatalogR.ItemType.MOB
                        && item.Rarity is Catalog.ItemsCatalogR.ItemRarity.COMMON;
                }

                if (filter.Equals("rare_mob", StringComparison.OrdinalIgnoreCase))
                {
                    return item.Type is Catalog.ItemsCatalogR.ItemType.MOB
                        && item.Rarity is Catalog.ItemsCatalogR.ItemRarity.RARE;
                }

                if (filter.Equals("adventure_crystal", StringComparison.OrdinalIgnoreCase))
                {
                    return item.Type is Catalog.ItemsCatalogR.ItemType.ADVENTURE_SCROLL;
                }

                if (filter.Equals("leaves", StringComparison.OrdinalIgnoreCase))
                {
                    return item.Name.Equals("leaves", StringComparison.OrdinalIgnoreCase)
                        || item.Name.Equals("leaves2", StringComparison.OrdinalIgnoreCase);
                }

                if (filter.Equals("bed", StringComparison.OrdinalIgnoreCase))
                {
                    return item.Name.Equals("bed", StringComparison.OrdinalIgnoreCase)
                        || item.Name.Equals("rainbow_bed", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        return !string.IsNullOrWhiteSpace(contextMetadata)
            && contextMetadata.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<Db.Earth.Models.Common.Rewards> ClampAdventureCrystalRewardsAsync(EarthDbContext earthDb, Guid profileId, Db.Earth.Models.Common.Rewards sourceRewards, CancellationToken cancellationToken)
    {
        if (!sourceRewards.Items.TryGetValue(CommonAdventureCrystalId, out var crystalRewardCount) || crystalRewardCount <= 0)
        {
            return sourceRewards;
        }

        var existingCount = await earthDb.StackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == profileId && item.ItemId == CommonAdventureCrystalId)
            .Select(item => item.Count)
            .FirstOrDefaultAsync(cancellationToken);

        var allowedGrant = int.Max(0, CrystalSlotCap - existingCount);
        var clampedCount = int.Min(crystalRewardCount, allowedGrant);
        if (clampedCount == crystalRewardCount)
        {
            return sourceRewards;
        }

        var copiedItems = new Dictionary<Guid, int>(sourceRewards.Items);
        if (clampedCount <= 0)
        {
            copiedItems.Remove(CommonAdventureCrystalId);
        }
        else
        {
            copiedItems[CommonAdventureCrystalId] = clampedCount;
        }

        return sourceRewards with { Items = copiedItems };
    }

    private static async Task RemoveTokensForChallengesAsync(EarthDbContext earthDb, Guid profileId, IReadOnlyCollection<Guid> challengeIds, CancellationToken cancellationToken)
    {
        if (challengeIds.Count is 0)
        {
            return;
        }

        var progressTokens = await earthDb.Tokens
            .OfType<ChallengeProgressTokenEF>()
            .AsTracking()
            .Where(token => token.ProfileId == profileId && challengeIds.Contains(token.ChallengeId))
            .ToListAsync(cancellationToken);

        if (progressTokens.Count > 0)
        {
            earthDb.Tokens.RemoveRange(progressTokens);
        }

        var completeTokens = await earthDb.Tokens
            .OfType<ChallengeCompleteTokenEF>()
            .AsTracking()
            .Where(token => token.ProfileId == profileId && challengeIds.Contains(token.ChallengeId))
            .ToListAsync(cancellationToken);

        if (completeTokens.Count > 0)
        {
            earthDb.Tokens.RemoveRange(completeTokens);
        }
    }

    private static DateTimeOffset NextUtcMidnight(DateTimeOffset now)
        => new(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);

    private static ChallengeDefinitionEF PickWeightedRandom(IReadOnlyList<ChallengeDefinitionEF> candidates)
    {
        var totalWeight = 0;
        foreach (var candidate in candidates)
        {
            totalWeight += int.Max(1, candidate.Weight);
        }

        var roll = Random.Shared.Next(totalWeight);
        var cumulative = 0;
        foreach (var candidate in candidates)
        {
            cumulative += int.Max(1, candidate.Weight);
            if (roll < cumulative)
            {
                return candidate;
            }
        }

        return candidates[^1];
    }

    private static List<ChallengeDefinitionEF> PickDistinctWeightedRandom(List<ChallengeDefinitionEF> pool, int count, HashSet<Guid> avoidIds)
    {
        var preferred = pool.Where(challenge => !avoidIds.Contains(challenge.Id)).ToList();
        var fallback = pool.Where(challenge => avoidIds.Contains(challenge.Id)).ToList();

        var result = new List<ChallengeDefinitionEF>(int.Min(count, pool.Count));

        while (result.Count < count && preferred.Count > 0)
        {
            var picked = PickWeightedRandom(preferred);
            result.Add(picked);
            preferred.Remove(picked);
        }

        while (result.Count < count && fallback.Count > 0)
        {
            var picked = PickWeightedRandom(fallback);
            result.Add(picked);
            fallback.Remove(picked);
        }

        return result;
    }
}
