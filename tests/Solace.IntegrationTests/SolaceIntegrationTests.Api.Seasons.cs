using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private static async Task<JsonObject> GetChallengesJsonAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync("/1/api/v1.1/player/challenges", cancellationToken);
        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();
        return json!;
    }

    private static async Task RedeemOneTappableAsync(HttpClient client, double latitude, double longitude, CancellationToken cancellationToken)
    {
        var latStr = latitude.ToString(CultureInfo.InvariantCulture);
        var lonStr = longitude.ToString(CultureInfo.InvariantCulture);

        using var locationsResponse = await client.GetAsync($"/1/api/v1.1/locations/{latStr}/{lonStr}", cancellationToken);
        await Assert.That(locationsResponse).IsOk();

        var locationsJson = await locationsResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var locationsResult = (locationsJson!["result"] ?? locationsJson["Result"]) as JsonObject;
        var activeLocations = (locationsResult!["activeLocations"] ?? locationsResult["ActiveLocations"]) as JsonArray;
        await Assert.That(activeLocations).IsNotNull();

        JsonObject? tappableToRedeem = null;
        var now = DateTimeOffset.UtcNow;
        foreach (var locationNode in activeLocations!)
        {
            if (locationNode is JsonObject locationObj
                && string.Equals((locationObj["type"] ?? locationObj["Type"])?.GetValue<string>(), "TAPPABLE", StringComparison.OrdinalIgnoreCase))
            {
                var spawnTimeStr = (locationObj["spawnTime"] ?? locationObj["SpawnTime"])?.GetValue<string>();
                var expStr = (locationObj["expirationTime"] ?? locationObj["ExpirationTime"])?.GetValue<string>();

                if (spawnTimeStr is not null && expStr is not null
                    && DateTimeOffset.TryParse(spawnTimeStr, CultureInfo.InvariantCulture, out var spawnTime)
                    && DateTimeOffset.TryParse(expStr, CultureInfo.InvariantCulture, out var expirationTime)
                    && spawnTime <= now && expirationTime > now)
                {
                    tappableToRedeem = locationObj;
                    break;
                }

                tappableToRedeem ??= locationObj;
            }
        }

        await Assert.That(tappableToRedeem).IsNotNull();

        var tappableId = (tappableToRedeem!["id"] ?? tappableToRedeem["Id"])?.GetValue<string>();
        var tileId = (tappableToRedeem["tileId"] ?? tappableToRedeem["TileId"])?.GetValue<string>();
        var coordinate = (tappableToRedeem["coordinate"] ?? tappableToRedeem["Coordinate"]) as JsonObject;
        var lat = (coordinate!["latitude"] ?? coordinate["Latitude"])?.GetValue<double>() ?? latitude;
        var lon = (coordinate["longitude"] ?? coordinate["Longitude"])?.GetValue<double>() ?? longitude;

        var redeemPayload = $$"""
            {
                "Id": "{{tappableId}}",
                "PlayerCoordinate": {
                    "Latitude": {{lat.ToString(CultureInfo.InvariantCulture)}},
                    "Longitude": {{lon.ToString(CultureInfo.InvariantCulture)}}
                }
            }
            """;

        using var redeemResponse = await client.PostAsync(
            $"/1/api/v1.1/tappables/{tileId}",
            new StringContent(redeemPayload, Encoding.UTF8, "application/json"),
            cancellationToken);

        await Assert.That(redeemResponse).IsOk();
    }

    private async Task CraftAndCollectRedstoneAsync(HttpClient client, CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var item = await earthDb.StackableItems
                .FirstOrDefaultAsync(stack => stack.ProfileId == _fixture.ProfileId && stack.ItemId == RedstoneBlockItemId, cancellationToken);

            if (item is not null)
            {
                item.Count += 2;
            }
            else
            {
                earthDb.StackableItems.Add(new StackableItemEF(_fixture.ProfileId, RedstoneBlockItemId, 2));
            }

            var craftingSlots = await earthDb.CraftingSlots.FirstAsync(slots => slots.Id == _fixture.ProfileId, cancellationToken);
            craftingSlots.Slots[0].ActiveJob = null;

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        var startPayload = $$"""
            {
                "SessionId": "season-test-craft",
                "RecipeId": "{{RedstoneCraftingRecipeId}}",
                "Multiplier": 1,
                "Ingredients": [
                    {
                        "ItemId": "{{RedstoneBlockItemId}}",
                        "Quantity": 1,
                        "ItemInstanceIds": []
                    }
                ]
            }
            """;

        using var startResponse = await client.PostAsync(
            "/1/api/v1.1/crafting/1/start",
            new StringContent(startPayload, Encoding.UTF8, "application/json"),
            cancellationToken);
        await Assert.That(startResponse).IsOk();

        using var collectRequest = new HttpRequestMessage(HttpMethod.Post, "/1/api/v1.1/crafting/1/collectItems");
        collectRequest.Headers.Add(TestTimeOffsetHeaderName, TimeSpan.FromMinutes(5).ToString("c", System.Globalization.CultureInfo.InvariantCulture));
        using var collectResponse = await client.SendAsync(collectRequest, cancellationToken);
        await Assert.That(collectResponse).IsOk();
    }

    private async Task SmeltAndCollectIronAsync(HttpClient client, CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var ironOre = await earthDb.StackableItems
                .FirstOrDefaultAsync(stack => stack.ProfileId == _fixture.ProfileId && stack.ItemId == IronOreItemId, cancellationToken);
            if (ironOre is not null)
            {
                ironOre.Count += 2;
            }
            else
            {
                earthDb.StackableItems.Add(new StackableItemEF(_fixture.ProfileId, IronOreItemId, 2));
            }

            var coal = await earthDb.StackableItems
                .FirstOrDefaultAsync(stack => stack.ProfileId == _fixture.ProfileId && stack.ItemId == CoalItemId, cancellationToken);
            if (coal is not null)
            {
                coal.Count += 2;
            }
            else
            {
                earthDb.StackableItems.Add(new StackableItemEF(_fixture.ProfileId, CoalItemId, 2));
            }

            var smeltingSlots = await earthDb.SmeltingSlots.FirstAsync(slots => slots.Id == _fixture.ProfileId, cancellationToken);
            smeltingSlots.Slots[0].ActiveJob = null;

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        var startPayload = $$"""
            {
                "SessionId": "season-test-smelt",
                "RecipeId": "{{IronSmeltingRecipeId}}",
                "Multiplier": 1,
                "Input": {
                    "ItemId": "{{IronOreItemId}}",
                    "Quantity": 1,
                    "ItemInstanceIds": []
                },
                "Fuel": {
                    "ItemId": "{{CoalItemId}}",
                    "Quantity": 1,
                    "ItemInstanceIds": []
                }
            }
            """;

        using var startResponse = await client.PostAsync(
            "/1/api/v1.1/smelting/1/start",
            new StringContent(startPayload, Encoding.UTF8, "application/json"),
            cancellationToken);
        await Assert.That(startResponse).IsOk();

        using var collectRequest = new HttpRequestMessage(HttpMethod.Post, "/1/api/v1.1/smelting/1/collectItems");
        collectRequest.Headers.Add(TestTimeOffsetHeaderName, TimeSpan.FromMinutes(5).ToString("c", System.Globalization.CultureInfo.InvariantCulture));
        using var collectResponse = await client.SendAsync(collectRequest, cancellationToken);
        await Assert.That(collectResponse).IsOk();
    }

    [Test, NotInParallel]
    public async Task Seasons_NoActiveSeason_GetChallengesReturnsFallbackStub(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        await helper.DeactivateAllSeasonsAsync(cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var json = await GetChallengesJsonAsync(client, cancellationToken);

        var result = (json["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var challenges = (result!["challenges"] ?? result["Challenges"]) as JsonObject;
        await Assert.That(challenges).IsNotNull();
        var seasonChallengeCount = CountSeasonChallenges(challenges!);
        await Assert.That(seasonChallengeCount).IsEqualTo(2);
        await Assert.That(challenges!.ContainsKey("00000000-0000-0000-0000-000000000001")).IsTrue();
        await Assert.That(challenges.ContainsKey("00000000-0000-0000-0000-000000000002")).IsTrue();

        var activeChallengeId = (result["activeSeasonChallenge"] ?? result["ActiveSeasonChallenge"])?.GetValue<string>();
        await Assert.That(activeChallengeId).IsEqualTo(Guid.Empty.ToString());
    }

    [Test, NotInParallel]
    public async Task Seasons_ActivateSeason_GetChallengesReturnsSeededGraphAndAnchors(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedStandardDagSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var json = await GetChallengesJsonAsync(client, cancellationToken);

        var result = (json["result"] ?? json["Result"]) as JsonObject;
        var challenges = (result!["challenges"] ?? result["Challenges"]) as JsonObject;
        await Assert.That(challenges).IsNotNull();

        // 5 seeded challenges + 3 hidden order==0 anchor slots (Slot 0, Slot 1, Slot 2)
        await Assert.That(CountSeasonChallenges(challenges!)).IsEqualTo(8);

        var slot0Id = seeded.SeasonId.ToString();
        var slot1Id = SeasonTestHelper.GetSeasonSlotGuid(seeded.SeasonId, 1).ToString();
        var slot2Id = SeasonTestHelper.GetSeasonSlotGuid(seeded.SeasonId, 2).ToString();

        await Assert.That(challenges.ContainsKey(slot0Id)).IsTrue();
        await Assert.That(challenges.ContainsKey(slot1Id)).IsTrue();
        await Assert.That(challenges.ContainsKey(slot2Id)).IsTrue();

        var slot0 = challenges[slot0Id] as JsonObject;
        await Assert.That((slot0!["order"] ?? slot0["Order"])?.GetValue<int>()).IsEqualTo(0);
        await Assert.That(slot0["parentId"] ?? slot0["ParentId"]).IsNull();

        var node1 = challenges[seeded.Node1RootId.ToString()] as JsonObject;
        var node2 = challenges[seeded.Node2CraftMilestoneId.ToString()] as JsonObject;
        var node5 = challenges[seeded.Node5CapstoneId.ToString()] as JsonObject;

        await Assert.That((node1!["state"] ?? node1["State"])?.GetValue<string>()).IsEqualTo("Active");
        await Assert.That((node2!["state"] ?? node2["State"])?.GetValue<string>()).IsEqualTo("Locked");
        await Assert.That((node5!["state"] ?? node5["State"])?.GetValue<string>()).IsEqualTo("Locked");

        var node2Props = (node2["clientProperties"] ?? node2["ClientProperties"]) as JsonObject;
        var node5Props = (node5["clientProperties"] ?? node5["ClientProperties"]) as JsonObject;
        await Assert.That(node2Props!["rewardSparkles"]?.GetValue<string>()).IsEqualTo("true");
        await Assert.That(node5Props!["rewardSparkles"]?.GetValue<string>()).IsEqualTo("true");
        await Assert.That(node5Props["isFinalSeasonChallenge"]?.GetValue<string>()).IsEqualTo("1");
    }

    [Test, NotInParallel]
    public async Task Seasons_SelectChallenge_ValidInvalidAndClear(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedStandardDagSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // Select valid challenge
        using var selectResponse = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.Node1RootId}", null, cancellationToken);
        await Assert.That(selectResponse).IsOk();

        var selectJson = await selectResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var updates = (selectJson!["updates"] ?? selectJson["Updates"]) as JsonObject;
        await Assert.That(updates).IsNotNull();
        await Assert.That(updates!.ContainsKey("challenges")).IsTrue();
        await Assert.That(updates.ContainsKey("tokens")).IsTrue();

        var challengesJson = await GetChallengesJsonAsync(client, cancellationToken);
        var result = (challengesJson["result"] ?? challengesJson["Result"]) as JsonObject;
        await Assert.That((result!["activeSeasonChallenge"] ?? result["ActiveSeasonChallenge"])?.GetValue<string>())
            .IsEqualTo(seeded.Node1RootId.ToString());

        // Switching to another challenge should not duplicate OOBESeasonChallengeSelectedTokenEF
        using var switchResponse = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.Node3TappableBranchId}", null, cancellationToken);
        await Assert.That(switchResponse).IsOk();

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var oobeCount = await earthDb.Tokens
                .OfType<OOBESeasonChallengeSelectedTokenEF>()
                .CountAsync(token => token.ProfileId == _fixture.ProfileId, cancellationToken);
            await Assert.That(oobeCount).IsEqualTo(1);
        }

        // Invalid challenge ID returns 400 BadRequest
        using var invalidResponse = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{Guid.NewGuid()}", null, cancellationToken);
        await Assert.That(invalidResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        // Guid.Empty clears active selection
        using var clearResponse = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{Guid.Empty}", null, cancellationToken);
        await Assert.That(clearResponse).IsOk();

        var afterClearJson = await GetChallengesJsonAsync(client, cancellationToken);
        var afterClearResult = (afterClearJson["result"] ?? afterClearJson["Result"]) as JsonObject;
        await Assert.That((afterClearResult!["activeSeasonChallenge"] ?? afterClearResult["ActiveSeasonChallenge"])?.GetValue<string>())
            .IsEqualTo(Guid.Empty.ToString());
    }

    [Test, NotInParallel]
    public async Task Seasons_ActionProgress_TappableAdvancesOnlyActiveChallenge(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedStandardDagSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        using var selectResponse = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.Node1RootId}", null, cancellationToken);
        await Assert.That(selectResponse).IsOk();

        await RedeemOneTappableAsync(client, 50.10, 14.10, cancellationToken);

        var json = await GetChallengesJsonAsync(client, cancellationToken);
        var result = (json["result"] ?? json["Result"]) as JsonObject;
        var challenges = (result!["challenges"] ?? result["Challenges"]) as JsonObject;

        var node1 = challenges![seeded.Node1RootId.ToString()] as JsonObject;
        var node3 = challenges[seeded.Node3TappableBranchId.ToString()] as JsonObject;

        await Assert.That((node1!["currentCount"] ?? node1["CurrentCount"])?.GetValue<int>()).IsEqualTo(1);
        await Assert.That((node1["percentComplete"] ?? node1["PercentComplete"])?.GetValue<int>()).IsEqualTo(50);
        await Assert.That((node3!["currentCount"] ?? node3["CurrentCount"])?.GetValue<int>()).IsEqualTo(0);

        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var progressToken = await earthDb.Tokens
            .OfType<ChallengeProgressTokenEF>()
            .FirstOrDefaultAsync(token => token.ProfileId == _fixture.ProfileId && token.ChallengeId == seeded.Node1RootId, cancellationToken);

        await Assert.That(progressToken).IsNotNull();
        await Assert.That(progressToken!.PreviousCount).IsEqualTo(0);
        await Assert.That(progressToken.CurrentCount).IsEqualTo(1);
        await Assert.That(progressToken.TotalThreshold).IsEqualTo(2);
    }

    [Test, NotInParallel]
    public async Task Seasons_ActionProgress_CraftAndSmeltTargetFiltering(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);

        // 1. Targeted CraftItem challenge (expects Redstone Dust)
        var craftSeason = await helper.SeedSimpleSeasonAsync(
            isActive: true,
            rootObjective: ObjectiveTypeEF.CraftItem,
            rootTarget: SeasonTestHelper.CraftOutputRedstoneDustId,
            rootThreshold: 1,
            cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        using var selectCraft = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{craftSeason.RootChallengeId}", null, cancellationToken);
        await Assert.That(selectCraft).IsOk();

        // Smelting Iron should NOT advance the CraftItem challenge
        await SmeltAndCollectIronAsync(client, cancellationToken);

        var beforeCraftJson = await GetChallengesJsonAsync(client, cancellationToken);
        var beforeCraftChallenges = ((beforeCraftJson["result"] ?? beforeCraftJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var craftNodeBefore = beforeCraftChallenges![craftSeason.RootChallengeId.ToString()] as JsonObject;
        await Assert.That((craftNodeBefore!["currentCount"] ?? craftNodeBefore["CurrentCount"])?.GetValue<int>()).IsEqualTo(0);

        // Crafting Redstone Dust SHOULD advance and complete it
        await CraftAndCollectRedstoneAsync(client, cancellationToken);

        var afterCraftJson = await GetChallengesJsonAsync(client, cancellationToken);
        var afterCraftChallenges = ((afterCraftJson["result"] ?? afterCraftJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var craftNodeAfter = afterCraftChallenges![craftSeason.RootChallengeId.ToString()] as JsonObject;
        await Assert.That((craftNodeAfter!["isComplete"] ?? craftNodeAfter["IsComplete"])?.GetValue<bool>()).IsTrue();

        // 2. Targeted SmeltItem challenge (expects Iron Ingot)
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var smeltSeason = await helper.SeedSimpleSeasonAsync(
            isActive: true,
            rootObjective: ObjectiveTypeEF.SmeltItem,
            rootTarget: SeasonTestHelper.SmeltOutputIronIngotId,
            rootThreshold: 1,
            cancellationToken: cancellationToken);

        using var selectSmelt = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{smeltSeason.RootChallengeId}", null, cancellationToken);
        await Assert.That(selectSmelt).IsOk();

        // Crafting Redstone should NOT advance the SmeltItem challenge
        await CraftAndCollectRedstoneAsync(client, cancellationToken);

        var beforeSmeltJson = await GetChallengesJsonAsync(client, cancellationToken);
        var beforeSmeltChallenges = ((beforeSmeltJson["result"] ?? beforeSmeltJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var smeltNodeBefore = beforeSmeltChallenges![smeltSeason.RootChallengeId.ToString()] as JsonObject;
        await Assert.That((smeltNodeBefore!["currentCount"] ?? smeltNodeBefore["CurrentCount"])?.GetValue<int>()).IsEqualTo(0);

        // Smelting Iron SHOULD advance and complete it
        await SmeltAndCollectIronAsync(client, cancellationToken);

        var afterSmeltJson = await GetChallengesJsonAsync(client, cancellationToken);
        var afterSmeltChallenges = ((afterSmeltJson["result"] ?? afterSmeltJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var smeltNodeAfter = afterSmeltChallenges![smeltSeason.RootChallengeId.ToString()] as JsonObject;
        await Assert.That((smeltNodeAfter!["isComplete"] ?? smeltNodeAfter["IsComplete"])?.GetValue<bool>()).IsTrue();
    }

    [Test, NotInParallel]
    public async Task Seasons_CompleteChallenge_GrantsRewardsAndUnlocksChildren(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedStandardDagSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        int rubiesBefore;
        int xpBefore;
        int rewardItemBefore;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            rubiesBefore = profile.Rubies.Earned;
            xpBefore = profile.Experience;
            rewardItemBefore = await earthDb.StackableItems
                .Where(stack => stack.ProfileId == _fixture.ProfileId && stack.ItemId == SeasonTestHelper.RewardItemId)
                .Select(stack => stack.Count)
                .FirstOrDefaultAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        using var selectResponse = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.Node1RootId}", null, cancellationToken);
        await Assert.That(selectResponse).IsOk();

        // Node 1 has TotalThreshold = 2 -> redeem 2 tappables
        await RedeemOneTappableAsync(client, 50.20, 14.20, cancellationToken);
        await RedeemOneTappableAsync(client, 50.21, 14.21, cancellationToken);

        var json = await GetChallengesJsonAsync(client, cancellationToken);
        var result = (json["result"] ?? json["Result"]) as JsonObject;
        var challenges = (result!["challenges"] ?? result["Challenges"]) as JsonObject;

        var node1 = challenges![seeded.Node1RootId.ToString()] as JsonObject;
        var node2 = challenges[seeded.Node2CraftMilestoneId.ToString()] as JsonObject;
        var node3 = challenges[seeded.Node3TappableBranchId.ToString()] as JsonObject;

        await Assert.That((node1!["state"] ?? node1["State"])?.GetValue<string>()).IsEqualTo("Completed");
        await Assert.That((node1["isComplete"] ?? node1["IsComplete"])?.GetValue<bool>()).IsTrue();
        await Assert.That((result["activeSeasonChallenge"] ?? result["ActiveSeasonChallenge"])?.GetValue<string>())
            .IsEqualTo(Guid.Empty.ToString());

        // Children unlocked
        await Assert.That((node2!["state"] ?? node2["State"])?.GetValue<string>()).IsEqualTo("Active");
        await Assert.That((node3!["state"] ?? node3["State"])?.GetValue<string>()).IsEqualTo("Active");

        // Verify rewards credited, activity log entry written, and ChallengeCompleteTokenEF created
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            await Assert.That(profile.Rubies.Earned).IsGreaterThanOrEqualTo(rubiesBefore + 10);
            await Assert.That(profile.Experience).IsGreaterThanOrEqualTo(xpBefore + 100);

            var rewardItemAfter = await earthDb.StackableItems
                .Where(stack => stack.ProfileId == _fixture.ProfileId && stack.ItemId == SeasonTestHelper.RewardItemId)
                .Select(stack => stack.Count)
                .FirstOrDefaultAsync(cancellationToken);
            await Assert.That(rewardItemAfter).IsGreaterThanOrEqualTo(rewardItemBefore + 3);

            var hasActivityLog = await earthDb.ActivityLogs
                .OfType<ChallengeCompletedEntryEF>()
                .AnyAsync(entry => entry.ProfileId == _fixture.ProfileId && entry.ChallengeId == seeded.Node1RootId, cancellationToken);
            await Assert.That(hasActivityLog).IsTrue();

            var hasCompleteToken = await earthDb.Tokens
                .OfType<ChallengeCompleteTokenEF>()
                .AnyAsync(token => token.ProfileId == _fixture.ProfileId && token.ChallengeId == seeded.Node1RootId, cancellationToken);
            await Assert.That(hasCompleteToken).IsTrue();
        }
    }

    [Test, NotInParallel]
    public async Task Seasons_RedeemChallengeCompleteToken_CollectsAndCleansProgressToken(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedSimpleSeasonAsync(isActive: true, rootThreshold: 1, cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        using var selectResponse = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.RootChallengeId}", null, cancellationToken);
        await Assert.That(selectResponse).IsOk();

        await RedeemOneTappableAsync(client, 50.30, 14.30, cancellationToken);

        Guid completeTokenId;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var completeToken = await earthDb.Tokens
                .OfType<ChallengeCompleteTokenEF>()
                .FirstOrDefaultAsync(token => token.ProfileId == _fixture.ProfileId && token.ChallengeId == seeded.RootChallengeId, cancellationToken);
            await Assert.That(completeToken).IsNotNull();
            completeTokenId = completeToken!.TokenId;

            var progressTokenExists = await earthDb.Tokens
                .OfType<ChallengeProgressTokenEF>()
                .AnyAsync(token => token.ProfileId == _fixture.ProfileId && token.ChallengeId == seeded.RootChallengeId, cancellationToken);
            await Assert.That(progressTokenExists).IsTrue();
        }

        using var redeemResponse = await client.PostAsync($"/1/api/v1.1/player/tokens/{completeTokenId}/redeem", null, cancellationToken);
        await Assert.That(redeemResponse).IsOk();

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var completeStillExists = await earthDb.Tokens.AnyAsync(token => token.TokenId == completeTokenId, cancellationToken);
            var progressStillExists = await earthDb.Tokens
                .OfType<ChallengeProgressTokenEF>()
                .AnyAsync(token => token.ProfileId == _fixture.ProfileId && token.ChallengeId == seeded.RootChallengeId, cancellationToken);

            await Assert.That(completeStillExists).IsFalse();
            await Assert.That(progressStillExists).IsFalse();
        }
    }

    [Test, NotInParallel]
    public async Task Seasons_Prerequisites_AndVsOrUnlocking(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedStandardDagSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        // Mark Node 1 and Node 3 complete directly so Node 4 (OR of [Node 2, Node 3]) should be Active,
        // while Node 5 (AND of [Node 2, Node 4]) must remain Locked.
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var now = DateTimeOffset.UtcNow;
            earthDb.PlayerChallengeProgresses.Add(new PlayerChallengeProgressEF
            {
                ProfileId = _fixture.ProfileId,
                ChallengeId = seeded.Node1RootId,
                CurrentCount = 2,
                IsComplete = true,
                State = ChallengeStateEF.Completed,
                CompletedAt = now,
            });
            earthDb.PlayerChallengeProgresses.Add(new PlayerChallengeProgressEF
            {
                ProfileId = _fixture.ProfileId,
                ChallengeId = seeded.Node3TappableBranchId,
                CurrentCount = 1,
                IsComplete = true,
                State = ChallengeStateEF.Completed,
                CompletedAt = now,
            });
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var json = await GetChallengesJsonAsync(client, cancellationToken);
        var challenges = ((json["result"] ?? json["Result"]) as JsonObject)!["challenges"] as JsonObject;

        var node2 = challenges![seeded.Node2CraftMilestoneId.ToString()] as JsonObject;
        var node4 = challenges[seeded.Node4OrGatedId.ToString()] as JsonObject;
        var node5 = challenges[seeded.Node5CapstoneId.ToString()] as JsonObject;

        await Assert.That((node2!["state"] ?? node2["State"])?.GetValue<string>()).IsEqualTo("Active");
        await Assert.That((node4!["state"] ?? node4["State"])?.GetValue<string>()).IsEqualTo("Active");
        await Assert.That((node5!["state"] ?? node5["State"])?.GetValue<string>()).IsEqualTo("Locked");
    }

    [Test, NotInParallel]
    public async Task Seasons_Capstone_AutoCompletesAndGrantsSuperPrize(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedStandardDagSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        // Pre-complete Node 1, Node 2, and Node 3; leave Node 4 (TappableCollected, threshold 1) as the final prereq for Node 5 (Capstone)
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var now = DateTimeOffset.UtcNow;
            earthDb.PlayerChallengeProgresses.AddRange(
                new PlayerChallengeProgressEF { ProfileId = _fixture.ProfileId, ChallengeId = seeded.Node1RootId, CurrentCount = 2, IsComplete = true, State = ChallengeStateEF.Completed, CompletedAt = now },
                new PlayerChallengeProgressEF { ProfileId = _fixture.ProfileId, ChallengeId = seeded.Node2CraftMilestoneId, CurrentCount = 1, IsComplete = true, State = ChallengeStateEF.Completed, CompletedAt = now },
                new PlayerChallengeProgressEF { ProfileId = _fixture.ProfileId, ChallengeId = seeded.Node3TappableBranchId, CurrentCount = 1, IsComplete = true, State = ChallengeStateEF.Completed, CompletedAt = now }
            );
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        int rubiesBefore;
        int xpBefore;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            rubiesBefore = profile.Rubies.Earned;
            xpBefore = profile.Experience;
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        using var selectNode4 = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.Node4OrGatedId}", null, cancellationToken);
        await Assert.That(selectNode4).IsOk();

        // Completing Node 4 satisfies Node 5's AND prerequisites [Node 2, Node 4] -> auto-completes Capstone!
        await RedeemOneTappableAsync(client, 50.40, 14.40, cancellationToken);

        var json = await GetChallengesJsonAsync(client, cancellationToken);
        var challenges = ((json["result"] ?? json["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var node5 = challenges![seeded.Node5CapstoneId.ToString()] as JsonObject;
        await Assert.That((node5!["state"] ?? node5["State"])?.GetValue<string>()).IsEqualTo("Completed");
        await Assert.That((node5["isComplete"] ?? node5["IsComplete"])?.GetValue<bool>()).IsTrue();

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var seasonProgress = await earthDb.PlayerSeasonProgresses
                .AsNoTracking()
                .FirstOrDefaultAsync(progress => progress.ProfileId == _fixture.ProfileId && progress.SeasonId == seeded.SeasonId, cancellationToken);
            await Assert.That(seasonProgress).IsNotNull();
            await Assert.That(seasonProgress!.IsCompleted).IsTrue();

            var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            // Node 4 (25 rubies) + Node 5 capstone (50 rubies, 500 XP)
            await Assert.That(profile.Rubies.Earned).IsGreaterThanOrEqualTo(rubiesBefore + 75);
            await Assert.That(profile.Experience).IsGreaterThanOrEqualTo(xpBefore + 500);

            var completeTokenChallengeIds = await earthDb.Tokens
                .OfType<ChallengeCompleteTokenEF>()
                .Where(token => token.ProfileId == _fixture.ProfileId)
                .Select(token => token.ChallengeId)
                .ToListAsync(cancellationToken);

            await Assert.That(completeTokenChallengeIds).Contains(seeded.Node5CapstoneId);
            await Assert.That(completeTokenChallengeIds).Contains(SeasonTestHelper.GetSeasonSlotGuid(seeded.SeasonId, 2));
            await Assert.That(completeTokenChallengeIds).Contains(seeded.SeasonId);
        }
    }

    [Test, NotInParallel]
    public async Task Seasons_ExpiredSeason_AutoDeactivatesOnFetch(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);

        var expiredSeason = await helper.SeedSimpleSeasonAsync(
            isActive: true,
            endDate: DateTimeOffset.UtcNow.AddMinutes(5),
            cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // Season is active before EndDate
        var activeJson = await GetChallengesJsonAsync(client, cancellationToken);
        var activeChallenges = ((activeJson["result"] ?? activeJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
        await Assert.That(CountSeasonChallenges(activeChallenges!)).IsGreaterThan(0);

        // Advance time past EndDate and verify auto-deactivation
        SetTimeOffset(client, TimeSpan.FromMinutes(10));
        var json = await GetChallengesJsonAsync(client, cancellationToken);
        var challenges = ((json["result"] ?? json["Result"]) as JsonObject)!["challenges"] as JsonObject;
        await Assert.That(challenges!.ContainsKey(expiredSeason.SeasonId.ToString())).IsFalse();
        await Assert.That(CountSeasonChallenges(challenges)).IsEqualTo(2);

        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var seasonInDb = await earthDb.Seasons.AsNoTracking().FirstAsync(season => season.Id == expiredSeason.SeasonId, cancellationToken);
        await Assert.That(seasonInDb.IsActive).IsFalse();
        await Assert.That(seasonInDb.StartDate).IsNull();
        await Assert.That(seasonInDb.EndDate).IsNull();
    }

    private static int CountSeasonChallenges(JsonObject challenges)
    {
        var count = 0;
        foreach (var (_, node) in challenges)
        {
            if (node is JsonObject obj)
            {
                var duration = (obj["duration"] ?? obj["Duration"])?.GetValue<string>();
                if (string.Equals(duration, "Season", StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }
        }

        return count;
    }
}
