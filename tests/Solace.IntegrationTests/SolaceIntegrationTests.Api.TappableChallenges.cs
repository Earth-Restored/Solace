using System.Globalization;
using System.Net;
using System.Text;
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
    private static async Task<JsonObject?> RedeemNextAvailableTappableAsync(HttpClient client, HashSet<string> alreadyRedeemedIds, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;

        for (var tileAttempt = 0; tileAttempt < 25; tileAttempt++)
        {
            var queryLat = (50.10 + tileAttempt * 0.015).ToString(CultureInfo.InvariantCulture);
            var queryLon = (14.10 + tileAttempt * 0.015).ToString(CultureInfo.InvariantCulture);

            using var locationsResponse = await client.GetAsync($"/1/api/v1.1/locations/{queryLat}/{queryLon}", cancellationToken);
            if (!locationsResponse.IsSuccessStatusCode)
            {
                continue;
            }

            var locationsJson = await locationsResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var activeLocations = ((locationsJson?["result"] ?? locationsJson?["Result"]) as JsonObject)?["activeLocations"] as JsonArray;
            if (activeLocations is null)
            {
                continue;
            }

            foreach (var node in activeLocations)
            {
                if (node is not JsonObject locObj)
                {
                    continue;
                }

                if (!string.Equals((locObj["type"] ?? locObj["Type"])?.GetValue<string>(), "TAPPABLE", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var tappableId = (locObj["id"] ?? locObj["Id"])?.GetValue<string>();
                var tileId = (locObj["tileId"] ?? locObj["TileId"])?.GetValue<string>();
                if (tappableId is null || tileId is null || alreadyRedeemedIds.Contains(tappableId))
                {
                    continue;
                }

                var expStr = (locObj["expirationTime"] ?? locObj["ExpirationTime"])?.GetValue<string>();
                if (expStr is not null && DateTimeOffset.TryParse(expStr, CultureInfo.InvariantCulture, out var exp) && exp <= now)
                {
                    continue;
                }

                var coordinate = (locObj["coordinate"] ?? locObj["Coordinate"]) as JsonObject;
                var lat = (coordinate?["latitude"] ?? coordinate?["Latitude"])?.GetValue<double>() ?? 50.10;
                var lon = (coordinate?["longitude"] ?? coordinate?["Longitude"])?.GetValue<double>() ?? 14.10;

                var payload = $$"""
                    {
                        "Id": "{{tappableId}}",
                        "PlayerCoordinate": {
                            "Latitude": {{lat.ToString(CultureInfo.InvariantCulture)}},
                            "Longitude": {{lon.ToString(CultureInfo.InvariantCulture)}}
                        }
                    }
                    """;

                using var redeemResp = await client.PostAsync(
                    $"/1/api/v1.1/tappables/{tileId}",
                    new StringContent(payload, Encoding.UTF8, "application/json"),
                    cancellationToken);

                if (redeemResp.IsSuccessStatusCode)
                {
                    alreadyRedeemedIds.Add(tappableId);
                    return await redeemResp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
                }
            }
        }

        return null;
    }

    [Test, NotInParallel]
    public async Task TappableChallenges_RedeemTappable_DropsChallengeRespectsCapAndRemoveEndpointWorks(CancellationToken cancellationToken)
    {
        await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, ChallengeDurationEF.PersonalContinuous, cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        HashSet<string> redeemedTappables = [];
        List<Guid> droppedChallengeIds = [];

        for (var i = 0; i < 3; i++)
        {
            var redeemJson = await RedeemNextAvailableTappableAsync(client, redeemedTappables, cancellationToken);
            await Assert.That(redeemJson).IsNotNull();

            var token = ((redeemJson!["result"] ?? redeemJson["Result"]) as JsonObject)?["token"] as JsonObject;
            var rewards = (token?["rewards"] ?? token?["Rewards"]) as JsonObject;
            var rewardChallenges = (rewards?["challenges"] ?? rewards?["Challenges"]) as JsonArray;

            await Assert.That(rewardChallenges).IsNotNull();
            await Assert.That(rewardChallenges!.Count).IsEqualTo(1);

            var rewardChallenge = rewardChallenges[0] as JsonObject;
            var challengeIdStr = (rewardChallenge?["challengeId"] ?? rewardChallenge?["ChallengeId"])?.GetValue<string>();
            var rarityStr = (rewardChallenge?["rarity"] ?? rewardChallenge?["Rarity"])?.GetValue<string>();

            await Assert.That(challengeIdStr).IsNotNull();
            await Assert.That(rarityStr).IsNotNull();
            droppedChallengeIds.Add(Guid.Parse(challengeIdStr!));

            var updates = (redeemJson["updates"] ?? redeemJson["Updates"]) as JsonObject;
            await Assert.That((updates?["challenges"] ?? updates?["Challenges"])?.GetValue<int>()).IsNotNull();
        }

        // 4th redemption must NOT drop a 4th challenge (3-slot cap, no auto-replace)
        var fourthRedeemJson = await RedeemNextAvailableTappableAsync(client, redeemedTappables, cancellationToken);
        await Assert.That(fourthRedeemJson).IsNotNull();
        var fourthChallenges = ((((fourthRedeemJson!["result"] ?? fourthRedeemJson["Result"]) as JsonObject)?["token"] as JsonObject)?["rewards"] as JsonObject)?["challenges"] as JsonArray;
        await Assert.That(fourthChallenges?.Count ?? 0).IsEqualTo(0);

        // Verify all 3 appear in GET /player/challenges with Duration=PersonalContinuous, Rarity set, EndTimeUtc absent
        var challengesJson = await GetChallengesJsonAsync(client, cancellationToken);
        var challenges = ((challengesJson["result"] ?? challengesJson["Result"]) as JsonObject)!["challenges"] as JsonObject;

        foreach (var droppedId in droppedChallengeIds)
        {
            var record = challenges![droppedId.ToString()] as JsonObject;
            await Assert.That(record).IsNotNull();
            await Assert.That((record!["duration"] ?? record["Duration"])?.GetValue<string>()).IsEqualTo("PersonalContinuous");
            await Assert.That((record["rarity"] ?? record["Rarity"])?.GetValue<string>()).IsNotNull();
            await Assert.That(record.ContainsKey("endTimeUtc")).IsFalse();
        }

        // DELETE /1/api/v1.1/challenges/continuous/{id}/remove removes the challenge and bumps updates
        var idToRemove = droppedChallengeIds[0];
        using (var removeResp = await client.DeleteAsync($"/1/api/v1.1/challenges/continuous/{idToRemove}/remove", cancellationToken))
        {
            await Assert.That(removeResp).IsOk();
            var removeJson = await removeResp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var updates = (removeJson!["updates"] ?? removeJson["Updates"]) as JsonObject;
            await Assert.That((updates?["challenges"] ?? updates?["Challenges"])?.GetValue<int>()).IsNotNull();
        }

        using (var removeAgainResp = await client.DeleteAsync($"/1/api/v1.1/challenges/continuous/{idToRemove}/remove", cancellationToken))
        {
            await Assert.That(removeAgainResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }

        var afterRemoveJson = await GetChallengesJsonAsync(client, cancellationToken);
        var afterRemoveChallenges = ((afterRemoveJson["result"] ?? afterRemoveJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
        await Assert.That(afterRemoveChallenges!.ContainsKey(idToRemove.ToString())).IsFalse();
    }

    [Test, NotInParallel]
    public async Task TappableChallenges_CompletionAndClaim_GrantsRewardsLogsActivityAndFreesSlot(CancellationToken cancellationToken)
    {
        await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, ChallengeDurationEF.PersonalContinuous, cancellationToken);

        var defId = Guid.CreateVersion7();
        var instanceId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        try
        {
            int initialRubies;
            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(profile => profile.Id == _fixture.ProfileId, cancellationToken);
                initialRubies = profile.Rubies.Earned;

                earthDb.Challenges.Add(new ChallengeDefinitionEF
                {
                    Id = defId,
                    Category = ChallengeCategoryEF.Activity,
                    Duration = ChallengeDurationEF.PersonalContinuous,
                    Type = ChallengeTypeEF.Regular,
                    CategoryKey = "progression",
                    Rarity = RarityEF.Rare,
                    IsEnabled = true,
                    TotalThreshold = 1,
                    ObjectiveType = ObjectiveTypeEF.CraftItem,
                    ObjectiveTarget = null,
                    Rewards = new Rewards(Rubies: 11, ExperiencePoints: 90, Level: null, Items: [], Buildplates: [], Challenges: [], PersonaItems: []),
                });

                earthDb.PlayerChallengeAssignments.Add(new PlayerChallengeAssignmentEF
                {
                    InstanceId = instanceId,
                    ProfileId = _fixture.ProfileId,
                    ChallengeId = defId,
                    GroupId = Guid.NewGuid(),
                    Duration = ChallengeDurationEF.PersonalContinuous,
                    Order = 0,
                    CurrentCount = 0,
                    State = ChallengeStateEF.Active,
                    IsComplete = false,
                    AssignedAt = now,
                    EndTimeUtc = null,
                });

                await earthDb.SaveChangesAsync(cancellationToken);
            }

            using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
            await CraftAndCollectRedstoneAsync(client, cancellationToken);

            var (tokens, _) = await GetTokensAsync(client, cancellationToken);
            var completeToken = tokens.FirstOrDefault(token =>
                token.ClientType == "challenge.completed"
                && string.Equals(token.ClientProperties["challengeid"]?.GetValue<string>(), instanceId.ToString(), StringComparison.OrdinalIgnoreCase));

            await Assert.That(completeToken).IsNotNull();
            await Assert.That(completeToken!.ClientProperties.ContainsKey("expirationtimeutc")).IsFalse();

            using (var redeemResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{completeToken.TokenId}/redeem", null, cancellationToken))
            {
                await Assert.That(redeemResp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(profile => profile.Id == _fixture.ProfileId, cancellationToken);
                await Assert.That(profile.Rubies.Earned).IsEqualTo(initialRubies + 11);

                var assignmentStillExists = await earthDb.PlayerChallengeAssignments
                    .AnyAsync(assignment => assignment.ProfileId == _fixture.ProfileId && assignment.InstanceId == instanceId, cancellationToken);
                await Assert.That(assignmentStillExists).IsFalse();

                var logEntry = await earthDb.ActivityLogs
                    .OfType<ChallengeCompletedEntryEF>()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(entry => entry.ProfileId == _fixture.ProfileId && entry.ChallengeId == defId && entry.Duration == ChallengeDurationEF.PersonalContinuous, cancellationToken);
                await Assert.That(logEntry).IsNotNull();
            }
        }
        finally
        {
            await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, ChallengeDurationEF.PersonalContinuous, cancellationToken);
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            await earthDb.Challenges.Where(challenge => challenge.Id == defId).ExecuteDeleteAsync(cancellationToken);
            await NotifyChallengesDataUpdatedAsync(cancellationToken);
        }
    }

    [Test, NotInParallel]
    public async Task TappableChallenges_WebPortalEndpoints_CrudAndValidation(CancellationToken cancellationToken)
    {
        using var webPortalClient = await CreateAuthenticatedWebPortalClientAsync(cancellationToken);

        Guid? createdId = null;
        try
        {
            var createCmd = new SaveTappableChallengeCommand(
                Category: "collection",
                Rarity: ChallengeRarityDto.Epic,
                TotalThreshold: 2,
                ObjectiveType: ChallengeObjectiveTypeDto.CollectItem,
                ObjectiveTarget: null,
                ObjectiveMetadata: "rare_mob",
                Weight: 3,
                IsEnabled: true,
                Translations: new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal)
                {
                    ["en_US"] = new("Test Epic Mob", "Collect 1 rare mob", "Collect %d rare mobs"),
                },
                Rewards: new SeasonRewardsDto(Rubies: 15, ExperiencePoints: 200, Level: null, Items: [], Buildplates: [], PersonaItems: [])
            );

            using var createResp = await webPortalClient.PostAsJsonAsync("/api/challenges/tappable", createCmd, cancellationToken);
            await Assert.That(createResp).IsOk();
            var created = await createResp.Content.ReadFromJsonAsync<TappableChallengeDto>(cancellationToken);
            await Assert.That(created).IsNotNull();
            createdId = created!.Id;
            await Assert.That(created.Rarity).IsEqualTo(ChallengeRarityDto.Epic);
            await Assert.That(created.ObjectiveMetadata).IsEqualTo("rare_mob");

            var list = await webPortalClient.GetFromJsonAsync<List<TappableChallengeDto>>("/api/challenges/tappable", cancellationToken);
            await Assert.That(list).IsNotNull();
            await Assert.That(list!.Any(challenge => challenge.Id == createdId)).IsTrue();

            var updateCmd = createCmd with { Rarity = ChallengeRarityDto.Legendary, TotalThreshold = 4 };
            using var updateResp = await webPortalClient.PutAsJsonAsync($"/api/challenges/tappable/{createdId}", updateCmd, cancellationToken);
            await Assert.That(updateResp).IsOk();
            var updated = await updateResp.Content.ReadFromJsonAsync<TappableChallengeDto>(cancellationToken);
            await Assert.That(updated!.Rarity).IsEqualTo(ChallengeRarityDto.Legendary);
            await Assert.That(updated.TotalThreshold).IsEqualTo(4);

            using var deleteResp = await webPortalClient.DeleteAsync($"/api/challenges/tappable/{createdId}", cancellationToken);
            await Assert.That(deleteResp).IsOk();
            createdId = null;
        }
        finally
        {
            if (createdId is { } idToClean)
            {
                using var _ = await webPortalClient.DeleteAsync($"/api/challenges/tappable/{idToClean}", cancellationToken);
            }
        }
    }
}
