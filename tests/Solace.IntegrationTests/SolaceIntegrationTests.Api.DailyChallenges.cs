using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;
using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private async Task ClearPlayerAssignmentStateAsync(Guid profileId, ChallengeDurationEF? duration = null, CancellationToken cancellationToken = default)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        var query = earthDb.PlayerChallengeAssignments.Where(assignment => assignment.ProfileId == profileId);
        if (duration is { } durationValue)
        {
            query = query.Where(assignment => assignment.Duration == durationValue);
        }

        var instanceIds = await query.Select(assignment => assignment.InstanceId).ToListAsync(cancellationToken);
        await query.ExecuteDeleteAsync(cancellationToken);

        if (duration is null or ChallengeDurationEF.SignIn)
        {
            await earthDb.PlayerDailyLoginStates
                .Where(dailyLoginState => dailyLoginState.ProfileId == profileId)
                .ExecuteDeleteAsync(cancellationToken);
        }

        if (instanceIds.Count > 0)
        {
            await earthDb.Tokens
                .OfType<ChallengeProgressTokenEF>()
                .Where(token => token.ProfileId == profileId && instanceIds.Contains(token.ChallengeId))
                .ExecuteDeleteAsync(cancellationToken);

            await earthDb.Tokens
                .OfType<ChallengeCompleteTokenEF>()
                .Where(token => token.ProfileId == profileId && instanceIds.Contains(token.ChallengeId))
                .ExecuteDeleteAsync(cancellationToken);
        }

        if (duration is null)
        {
            await earthDb.Tokens
                .OfType<ChallengeProgressTokenEF>()
                .Where(token => token.ProfileId == profileId)
                .ExecuteDeleteAsync(cancellationToken);

            await earthDb.Tokens
                .OfType<ChallengeCompleteTokenEF>()
                .Where(token => token.ProfileId == profileId)
                .ExecuteDeleteAsync(cancellationToken);
        }

        var logQuery = earthDb.ActivityLogs
            .OfType<ChallengeCompletedEntryEF>()
            .Where(entry => entry.ProfileId == profileId);

        if (duration is { } logDuration)
        {
            logQuery = logQuery.Where(entry => entry.Duration == logDuration);
        }

        await logQuery.ExecuteDeleteAsync(cancellationToken);
    }

    [Test, NotInParallel]
    public async Task DailyChallenges_GeneratesThreePersonalTimedWithValidMetadataAndTranslations(CancellationToken cancellationToken)
    {
        await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, ChallengeDurationEF.PersonalTimed, cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var json = await GetChallengesJsonAsync(client, cancellationToken);

        var result = (json["result"] ?? json["Result"]) as JsonObject;
        var challenges = (result!["challenges"] ?? result["Challenges"]) as JsonObject;
        await Assert.That(challenges).IsNotNull();

        List<(Guid InstanceId, JsonObject Record)> dailyRecords = [];
        foreach (var (key, node) in challenges!)
        {
            if (node is JsonObject record
                && string.Equals((record["duration"] ?? record["Duration"])?.GetValue<string>(), "PersonalTimed", StringComparison.OrdinalIgnoreCase))
            {
                dailyRecords.Add((Guid.Parse(key), record));
            }
        }

        await Assert.That(dailyRecords.Count).IsEqualTo(3);

        var orders = dailyRecords
            .Select(record => (record.Record["order"] ?? record.Record["Order"])!.GetValue<int>())
            .OrderBy(order => order)
            .ToArray();
        await Assert.That(orders).IsEquivalentTo([0, 1, 2]);

        var now = DateTimeOffset.UtcNow;
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        foreach (var (instanceId, record) in dailyRecords)
        {
            var referenceId = Guid.Parse((record["referenceId"] ?? record["ReferenceId"])!.GetValue<string>());
            await Assert.That(instanceId).IsNotEqualTo(referenceId);
            await Assert.That((record["type"] ?? record["Type"])?.GetValue<string>()).IsEqualTo("Regular");
            await Assert.That((record["state"] ?? record["State"])?.GetValue<string>()).IsEqualTo("Active");
            await Assert.That((record["isComplete"] ?? record["IsComplete"])?.GetValue<bool>()).IsFalse();

            var endTimeStr = (record["endTimeUtc"] ?? record["EndTimeUtc"])?.GetValue<string>();
            await Assert.That(endTimeStr).IsNotNull();
            await Assert.That(DateTimeOffset.TryParse(endTimeStr, System.Globalization.CultureInfo.InvariantCulture, out var endTime)).IsTrue();
            await Assert.That(endTime).IsGreaterThan(now);

            var keys = new[]
            {
                $"challenge_{referenceId}.title",
                $"challenge_{referenceId}.desc.single",
                $"challenge_{referenceId}.desc.multiple",
            };

            var translations = await earthDb.ResourcePackTranslations
                .AsNoTracking()
                .Where(translation => translation.Language == "en_US" && keys.Contains(translation.Key))
                .ToListAsync(cancellationToken);

            await Assert.That(translations.Count).IsEqualTo(3);
        }
    }

    [Test, NotInParallel]
    public async Task DailyChallenges_SimultaneousProgressCompletionClaimAndDoubleClaimPrevention(CancellationToken cancellationToken)
    {
        await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, ChallengeDurationEF.PersonalTimed, cancellationToken);

        var def1Id = Guid.CreateVersion7();
        var def2Id = Guid.CreateVersion7();
        var inst1Id = Guid.NewGuid();
        var inst2Id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var endTime = now.AddHours(6);

        try
        {
            int initialXp;
            int initialRubies;

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(profile => profile.Id == _fixture.ProfileId, cancellationToken);
                initialXp = profile.Experience;
                initialRubies = profile.Rubies.Earned;

                earthDb.Challenges.Add(new ChallengeDefinitionEF
                {
                    Id = def1Id,
                    Category = ChallengeCategoryEF.Daily,
                    Duration = ChallengeDurationEF.PersonalTimed,
                    Type = ChallengeTypeEF.Regular,
                    CategoryKey = "progression",
                    IsEnabled = true,
                    TotalThreshold = 1,
                    ObjectiveType = ObjectiveTypeEF.CraftItem,
                    ObjectiveTarget = null,
                    Rewards = new Rewards(Rubies: 7, ExperiencePoints: 55, Level: null, Items: [], Buildplates: [], Challenges: [], PersonaItems: []),
                });

                earthDb.Challenges.Add(new ChallengeDefinitionEF
                {
                    Id = def2Id,
                    Category = ChallengeCategoryEF.Daily,
                    Duration = ChallengeDurationEF.PersonalTimed,
                    Type = ChallengeTypeEF.Regular,
                    CategoryKey = "building",
                    IsEnabled = true,
                    TotalThreshold = 20,
                    ObjectiveType = ObjectiveTypeEF.CraftItem,
                    ObjectiveTarget = null,
                    Rewards = new Rewards(Rubies: 0, ExperiencePoints: 80, Level: null, Items: [], Buildplates: [], Challenges: [], PersonaItems: []),
                });

                var batchId = Guid.NewGuid();
                earthDb.PlayerChallengeAssignments.Add(new PlayerChallengeAssignmentEF
                {
                    InstanceId = inst1Id,
                    ProfileId = _fixture.ProfileId,
                    ChallengeId = def1Id,
                    GroupId = batchId,
                    Duration = ChallengeDurationEF.PersonalTimed,
                    Order = 0,
                    CurrentCount = 0,
                    State = ChallengeStateEF.Active,
                    IsComplete = false,
                    AssignedAt = now,
                    EndTimeUtc = endTime,
                });

                earthDb.PlayerChallengeAssignments.Add(new PlayerChallengeAssignmentEF
                {
                    InstanceId = inst2Id,
                    ProfileId = _fixture.ProfileId,
                    ChallengeId = def2Id,
                    GroupId = batchId,
                    Duration = ChallengeDurationEF.PersonalTimed,
                    Order = 1,
                    CurrentCount = 0,
                    State = ChallengeStateEF.Active,
                    IsComplete = false,
                    AssignedAt = now,
                    EndTimeUtc = endTime,
                });

                await earthDb.SaveChangesAsync(cancellationToken);
            }

            using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

            // Craft Redstone Dust (yields 9): completes inst1 (threshold 1) and progresses inst2 (9/20) simultaneously
            await CraftAndCollectRedstoneAsync(client, cancellationToken);

            var (tokens, _) = await GetTokensAsync(client, cancellationToken);

            var progress1 = tokens.FirstOrDefault(token =>
                token.ClientType == "challenge.progress"
                && string.Equals(token.ClientProperties["challengeid"]?.GetValue<string>(), inst1Id.ToString(), StringComparison.OrdinalIgnoreCase));
            await Assert.That(progress1).IsNotNull();
            await Assert.That(progress1!.ClientProperties["challengereferenceid"]?.GetValue<string>()).IsEqualTo(def1Id.ToString());
            await Assert.That(progress1.ClientProperties["category"]?.GetValue<string>()).IsEqualTo("daily");
            await Assert.That(progress1.ClientProperties["currentcount"]?.GetValue<int>()).IsEqualTo(1);

            var progress2 = tokens.FirstOrDefault(token =>
                token.ClientType == "challenge.progress"
                && string.Equals(token.ClientProperties["challengeid"]?.GetValue<string>(), inst2Id.ToString(), StringComparison.OrdinalIgnoreCase));
            await Assert.That(progress2).IsNotNull();
            await Assert.That(progress2!.ClientProperties["challengereferenceid"]?.GetValue<string>()).IsEqualTo(def2Id.ToString());
            await Assert.That(progress2.ClientProperties["currentcount"]?.GetValue<int>()).IsEqualTo(9);

            var complete1 = tokens.FirstOrDefault(token =>
                token.ClientType == "challenge.completed"
                && string.Equals(token.ClientProperties["challengeid"]?.GetValue<string>(), inst1Id.ToString(), StringComparison.OrdinalIgnoreCase));
            await Assert.That(complete1).IsNotNull();
            await Assert.That(complete1!.ClientProperties["expirationtimeutc"]?.GetValue<string>()).IsNotNull();

            // Rewards are granted on claim, not before
            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var profileBeforeClaim = await earthDb.Profiles.AsNoTracking().FirstAsync(profile => profile.Id == _fixture.ProfileId, cancellationToken);
                await Assert.That(profileBeforeClaim.Rubies.Earned).IsEqualTo(initialRubies);
            }

            // Redeem ChallengeCompleteToken -> grants rewards, clears progress token, logs Activity Log
            using (var redeemResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{complete1.TokenId}/redeem", null, cancellationToken))
            {
                await Assert.That(redeemResp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var profileAfterClaim = await earthDb.Profiles.AsNoTracking().FirstAsync(profile => profile.Id == _fixture.ProfileId, cancellationToken);
                await Assert.That(profileAfterClaim.Experience).IsGreaterThanOrEqualTo(initialXp + 55);
                await Assert.That(profileAfterClaim.Rubies.Earned).IsEqualTo(initialRubies + 7);

                var assignment = await earthDb.PlayerChallengeAssignments.AsNoTracking()
                    .FirstAsync(assignment => assignment.ProfileId == _fixture.ProfileId && assignment.InstanceId == inst1Id, cancellationToken);
                await Assert.That(assignment.ClaimedAt).IsNotNull();

                var remainingProgress = await earthDb.Tokens
                    .OfType<ChallengeProgressTokenEF>()
                    .CountAsync(token => token.ProfileId == _fixture.ProfileId && token.ChallengeId == inst1Id, cancellationToken);
                await Assert.That(remainingProgress).IsEqualTo(0);

                var logEntry = await earthDb.ActivityLogs
                    .OfType<ChallengeCompletedEntryEF>()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(entry => entry.ProfileId == _fixture.ProfileId && entry.ChallengeId == def1Id && entry.Duration == ChallengeDurationEF.PersonalTimed, cancellationToken);
                await Assert.That(logEntry).IsNotNull();
            }

            // Second redeem must fail (400) and not double-grant rewards
            using (var secondRedeem = await client.PostAsync($"/1/api/v1.1/player/tokens/{complete1.TokenId}/redeem", null, cancellationToken))
            {
                await Assert.That(secondRedeem.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            }
        }
        finally
        {
            await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, ChallengeDurationEF.PersonalTimed, cancellationToken);
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            await earthDb.Challenges.Where(challenge => challenge.Id == def1Id || challenge.Id == def2Id).ExecuteDeleteAsync(cancellationToken);
            await NotifyChallengesDataUpdatedAsync(cancellationToken);
        }
    }

    [Test, NotInParallel]
    public async Task DailyChallenges_ExpireAndRegenerate_ReplacesExpiredWithFreshInstances(CancellationToken cancellationToken)
    {
        await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, ChallengeDurationEF.PersonalTimed, cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        var json1 = await GetChallengesJsonAsync(client, cancellationToken);
        var challenges1 = ((json1["result"] ?? json1["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var initialIds = challenges1!
            .Where(kv => kv.Value is JsonObject obj && string.Equals((obj["duration"] ?? obj["Duration"])?.GetValue<string>(), "PersonalTimed", StringComparison.OrdinalIgnoreCase))
            .Select(kv => Guid.Parse(kv.Key))
            .ToHashSet();
        await Assert.That(initialIds.Count).IsEqualTo(3);

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var past = DateTimeOffset.UtcNow.AddMinutes(-5);
            await earthDb.PlayerChallengeAssignments
                .Where(assignment => assignment.ProfileId == _fixture.ProfileId && assignment.Duration == ChallengeDurationEF.PersonalTimed)
                .ExecuteUpdateAsync(setters => setters.SetProperty(assignment => assignment.EndTimeUtc, past), cancellationToken);
        }

        using var genResp = await client.PostAsync("/1/api/v1.1/challenges/timed/generate", null, cancellationToken);
        await Assert.That(genResp).IsOk();
        var genJson = await genResp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var updates = (genJson!["updates"] ?? genJson["Updates"]) as JsonObject;
        await Assert.That(updates).IsNotNull();
        await Assert.That((updates!["challenges"] ?? updates["Challenges"])?.GetValue<int>()).IsNotNull();

        var json2 = await GetChallengesJsonAsync(client, cancellationToken);
        var challenges2 = ((json2["result"] ?? json2["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var newIds = challenges2!
            .Where(kv => kv.Value is JsonObject obj && string.Equals((obj["duration"] ?? obj["Duration"])?.GetValue<string>(), "PersonalTimed", StringComparison.OrdinalIgnoreCase))
            .Select(kv => Guid.Parse(kv.Key))
            .ToHashSet();

        await Assert.That(newIds.Count).IsEqualTo(3);
        await Assert.That(newIds.Intersect(initialIds).Count()).IsEqualTo(0);
    }

    [Test, NotInParallel]
    public async Task DailyChallenges_WebPortalEndpoints_CrudAndValidation(CancellationToken cancellationToken)
    {
        using var webPortalClient = await CreateAuthenticatedWebPortalClientAsync(cancellationToken);

        var invalidCmd = new SaveDailyChallengeCommand(
            Category: "invalid_cat",
            TotalThreshold: 3,
            ObjectiveType: ChallengeObjectiveTypeDto.TappableCollected,
            ObjectiveTarget: null,
            ObjectiveMetadata: null,
            Weight: 1,
            IsEnabled: true,
            Translations: new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal)
            {
                ["en_US"] = new("Bad", "Collect 1", "Collect %d"),
            },
            Rewards: new SeasonRewardsDto(0, 30, null, [], [], [])
        );

        using (var badResp = await webPortalClient.PostAsJsonAsync("/api/challenges/daily", invalidCmd, cancellationToken))
        {
            await Assert.That(badResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }

        Guid? createdId = null;
        try
        {
            var createCmd = new SaveDailyChallengeCommand(
                Category: "collection",
                TotalThreshold: 3,
                ObjectiveType: ChallengeObjectiveTypeDto.TappableCollected,
                ObjectiveTarget: null,
                ObjectiveMetadata: "chest",
                Weight: 2,
                IsEnabled: true,
                Translations: new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal)
                {
                    ["en_US"] = new("Test Daily Chest", "Collect 1 chest", "Collect %d chests"),
                },
                Rewards: new SeasonRewardsDto(Rubies: 2, ExperiencePoints: 45, Level: null, Items: [], Buildplates: [], PersonaItems: [])
            );

            using var createResp = await webPortalClient.PostAsJsonAsync("/api/challenges/daily", createCmd, cancellationToken);
            await Assert.That(createResp).IsOk();
            var created = await createResp.Content.ReadFromJsonAsync<DailyChallengeDto>(cancellationToken);
            await Assert.That(created).IsNotNull();
            createdId = created!.Id;
            await Assert.That(created.Category).IsEqualTo("collection");
            await Assert.That(created.ObjectiveMetadata).IsEqualTo("chest");
            await Assert.That(created.Weight).IsEqualTo(2);

            var list = await webPortalClient.GetFromJsonAsync<List<DailyChallengeDto>>("/api/challenges/daily", cancellationToken);
            await Assert.That(list).IsNotNull();
            await Assert.That(list!.Any(challenge => challenge.Id == createdId)).IsTrue();

            var fetched = await webPortalClient.GetFromJsonAsync<DailyChallengeDto>($"/api/challenges/daily/{createdId}", cancellationToken);
            await Assert.That(fetched).IsNotNull();
            await Assert.That(fetched!.Translations["en_US"].Title).IsEqualTo("Test Daily Chest");

            var updateCmd = createCmd with { TotalThreshold = 5, Weight = 4, IsEnabled = false };
            using var updateResp = await webPortalClient.PutAsJsonAsync($"/api/challenges/daily/{createdId}", updateCmd, cancellationToken);
            await Assert.That(updateResp).IsOk();
            var updated = await updateResp.Content.ReadFromJsonAsync<DailyChallengeDto>(cancellationToken);
            await Assert.That(updated!.TotalThreshold).IsEqualTo(5);
            await Assert.That(updated.Weight).IsEqualTo(4);
            await Assert.That(updated.IsEnabled).IsFalse();

            using var deleteResp = await webPortalClient.DeleteAsync($"/api/challenges/daily/{createdId}", cancellationToken);
            await Assert.That(deleteResp).IsOk();
            createdId = null;
        }
        finally
        {
            if (createdId is { } idToClean)
            {
                using var _ = await webPortalClient.DeleteAsync($"/api/challenges/daily/{idToClean}", cancellationToken);
            }
        }
    }
}
