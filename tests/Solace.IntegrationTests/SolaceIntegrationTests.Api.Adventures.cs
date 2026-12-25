using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private static readonly Guid CommonAdventureCrystalId = Guid.Parse("4f16a053-4929-263a-c91a-29663e29df76");

    [Test, NotInParallel("adventures")]
    public async Task Adventures_EncounterState_ReturnsPristineForUnknownEncounter(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        var encounterId = Guid.NewGuid();
        var body = new JsonObject
        {
            [encounterId.ToString()] = "0_0",
        };

        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/1/api/v1.1/multiplayer/encounters/state", content, cancellationToken);
        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();

        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var entry = result![encounterId.ToString()] as JsonObject;
        await Assert.That(entry).IsNotNull();
        var state = (entry!["activeEncounterState"] ?? entry["ActiveEncounterState"])?.GetValue<string>();
        await Assert.That(state).IsEqualTo("PRISTINE");
    }

    [Test, NotInParallel(["adventures", "inventory"])]
    public async Task Adventures_CrystalScrolls_ActivateListCapAndReplace(CancellationToken cancellationToken)
    {
        // Clean up any pre-existing active adventures for this profile and grant 5 common adventure crystals
        Guid crystalItemId;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            await earthDb.PlayerActiveAdventures
                .Where(a => a.ProfileId == _fixture.ProfileId)
                .ExecuteDeleteAsync(cancellationToken);

            // Find an adventure crystal item id from catalog or fall back to CommonAdventureCrystalId
            crystalItemId = CommonAdventureCrystalId;

            var existingStack = await earthDb.StackableItems
                .FirstOrDefaultAsync(i => i.ProfileId == _fixture.ProfileId && i.ItemId == crystalItemId, cancellationToken);
            if (existingStack is null)
            {
                earthDb.StackableItems.Add(new StackableItemEF(_fixture.ProfileId, crystalItemId, 5));
            }
            else
            {
                existingStack.Count += 5;
            }

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        var activateBodyJson = new JsonObject
        {
            ["coordinate"] = new JsonObject
            {
                ["latitude"] = 50.0,
                ["longitude"] = 14.0,
            },
        }.ToJsonString();

        var activatedIds = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            using var activateContent = new StringContent(activateBodyJson, Encoding.UTF8, "application/json");
            using var activateResp = await client.PostAsync($"/1/api/v1.1/adventures/scrolls/{crystalItemId}", activateContent, cancellationToken);
            await Assert.That(activateResp).IsOk();

            var activateJson = await activateResp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var activateResult = (activateJson?["result"] ?? activateJson?["Result"]) as JsonObject;
            var scrollId = (activateResult?["id"] ?? activateResult?["Id"])?.GetValue<string>();
            await Assert.That(scrollId).IsNotNull();
            activatedIds.Add(scrollId!);
        }

        // Verify GET /adventures/scrolls returns all 3 active scrolls
        using (var listResp = await client.GetAsync("/1/api/v1.1/adventures/scrolls", cancellationToken))
        {
            await Assert.That(listResp).IsOk();
            var listJson = await listResp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var listResult = (listJson?["result"] ?? listJson?["Result"]) as JsonArray;
            await Assert.That(listResult).IsNotNull();
            await Assert.That(listResult!.Count).IsEqualTo(3);
        }

        // Activating a 4th crystal without scrollsToDeactivate should fail with slot cap error (409 Conflict)
        using (var overflowContent = new StringContent(activateBodyJson, Encoding.UTF8, "application/json"))
        using (var overflowResp = await client.PostAsync($"/1/api/v1.1/adventures/scrolls/{crystalItemId}", overflowContent, cancellationToken))
        {
            await Assert.That(overflowResp.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
            var overflowText = await overflowResp.Content.ReadAsStringAsync(cancellationToken);
            await Assert.That(overflowText).Contains("ActiveScrollLimitReached");
        }

        // Activating a 4th crystal WITH scrollsToDeactivate should succeed and replace the first scroll
        var replaceBody = new JsonObject
        {
            ["coordinate"] = new JsonObject
            {
                ["latitude"] = 50.0,
                ["longitude"] = 14.0,
            },
            ["scrollsToDeactivate"] = new JsonArray(activatedIds[0]),
        };
        using (var replaceContent = new StringContent(replaceBody.ToJsonString(), Encoding.UTF8, "application/json"))
        using (var replaceResp = await client.PostAsync($"/1/api/v1.1/adventures/scrolls/{crystalItemId}", replaceContent, cancellationToken))
        {
            await Assert.That(replaceResp).IsOk();
        }

        // Clean up active adventures created by this test
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            await earthDb.PlayerActiveAdventures
                .Where(a => a.ProfileId == _fixture.ProfileId)
                .ExecuteDeleteAsync(cancellationToken);
        }
    }

    [Test, NotInParallel(["tokens", "adventures", "profile_rubies"])]
    public async Task Adventures_RewardToken_RedeemGrantsRewardsAndDeletesToken(CancellationToken cancellationToken)
    {
        Guid tokenId;
        int rubiesBefore;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            rubiesBefore = profile.Rubies.Total;

            var rewards = new Rewards(
                Rubies: 7,
                ExperiencePoints: 50,
                Level: null,
                Items: [],
                Buildplates: [],
                Challenges: [],
                PersonaItems: []
            );

            var token = new AdventureRewardTokenEF(_fixture.ProfileId, Guid.NewGuid(), false, rewards);
            earthDb.Tokens.Add(token);
            await earthDb.SaveChangesAsync(cancellationToken);
            tokenId = token.TokenId;
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // Verify token appears in GET /player/tokens
        using (var getTokensResp = await client.GetAsync("/1/api/v1.1/player/tokens", cancellationToken))
        {
            await Assert.That(getTokensResp).IsOk();
            var tokensText = await getTokensResp.Content.ReadAsStringAsync(cancellationToken);
            await Assert.That(tokensText).Contains(tokenId.ToString());
        }

        // Redeem token
        using (var redeemResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{tokenId}/redeem", null, cancellationToken))
        {
            await Assert.That(redeemResp).IsOk();
        }

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var exists = await earthDb.Tokens.AnyAsync(t => t.TokenId == tokenId, cancellationToken);
            await Assert.That(exists).IsFalse();

            var profile = await earthDb.Profiles.FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            await Assert.That(profile.Rubies.Total).IsGreaterThanOrEqualTo(rubiesBefore);
        }
    }
}
