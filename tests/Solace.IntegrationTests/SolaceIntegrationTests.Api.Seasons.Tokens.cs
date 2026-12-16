using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private sealed record WireToken(
        Guid TokenId,
        string ClientType,
        string Lifetime,
        JsonObject ClientProperties
    );

    private static async Task<(List<WireToken> Tokens, JsonObject? Updates)> GetTokensAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync("/1/api/v1.1/player/tokens", cancellationToken);
        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();

        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var tokensObj = (result!["tokens"] ?? result["Tokens"]) as JsonObject;
        await Assert.That(tokensObj).IsNotNull();

        var list = new List<WireToken>(tokensObj!.Count);
        foreach (var (key, value) in tokensObj)
        {
            if (value is JsonObject tokenObj && Guid.TryParse(key, out var tokenId))
            {
                var clientType = (tokenObj["clientType"] ?? tokenObj["ClientType"])?.GetValue<string>() ?? string.Empty;
                var lifetime = (tokenObj["lifetime"] ?? tokenObj["Lifetime"])?.GetValue<string>() ?? string.Empty;
                var clientProps = ((tokenObj["clientProperties"] ?? tokenObj["ClientProperties"]) as JsonObject) ?? [];
                list.Add(new WireToken(tokenId, clientType, lifetime, clientProps));
            }
        }

        var updates = (json["updates"] ?? json["Updates"]) as JsonObject;
        return (list, updates);
    }

    [Test, NotInParallel]
    public async Task Seasons_Tokens_FirstTimeEver_IssuesHelpPopupAndNewSeasonNotification(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // Fresh player calling /player/tokens BEFORE /player/challenges gets both FTUE_SEASONS (help popup) and NEW_SEASON_NOTIFICATION
        var (tokens, updates) = await GetTokensAsync(client, cancellationToken);

        await Assert.That(updates).IsNotNull();
        await Assert.That(updates!.ContainsKey("challenges")).IsTrue();

        var ftueToken = tokens.FirstOrDefault(token => token.ClientType == "0094tla");
        var newSeasonToken = tokens.FirstOrDefault(token => token.ClientType == "8_h9i_a");

        await Assert.That(ftueToken).IsNotNull();
        await Assert.That(ftueToken!.Lifetime).IsEqualTo("Persistent");
        await Assert.That(ftueToken.ClientProperties["seasonId"]?.GetValue<string>()).IsEqualTo(seeded.SeasonId.ToString());

        await Assert.That(newSeasonToken).IsNotNull();
        await Assert.That(newSeasonToken!.Lifetime).IsEqualTo("Transient");
        await Assert.That(newSeasonToken.ClientProperties["seasonId"]?.GetValue<string>()).IsEqualTo(seeded.SeasonId.ToString());

        // Both tokens can be redeemed cleanly
        using var redeemFtue = await client.PostAsync($"/1/api/v1.1/player/tokens/{ftueToken.TokenId}/redeem", null, cancellationToken);
        await Assert.That(redeemFtue).IsOk();

        using var redeemNotification = await client.PostAsync($"/1/api/v1.1/player/tokens/{newSeasonToken.TokenId}/redeem", null, cancellationToken);
        await Assert.That(redeemNotification).IsOk();

        var (remainingTokens, _) = await GetTokensAsync(client, cancellationToken);
        await Assert.That(remainingTokens.Any(token => token.TokenId == ftueToken.TokenId || token.TokenId == newSeasonToken.TokenId)).IsFalse();
    }

    [Test, NotInParallel]
    public async Task Seasons_Challenges_FirstTime_BumpsTokenUpdate(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var json = await GetChallengesJsonAsync(client, cancellationToken);

        var updates = (json["updates"] ?? json["Updates"]) as JsonObject;
        await Assert.That(updates).IsNotNull();
        await Assert.That(updates!.ContainsKey("tokens")).IsTrue();
    }

    [Test, NotInParallel]
    public async Task Seasons_StartupRace_ConcurrentTokensAndChallenges_NoDuplicates(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        using var client1 = await CreateAuthenticatedApiClientAsync(cancellationToken);
        using var client2 = await CreateAuthenticatedApiClientAsync(cancellationToken);

        var tokensTask = client1.GetAsync("/1/api/v1.1/player/tokens", cancellationToken);
        var challengesTask = client2.GetAsync("/1/api/v1.1/player/challenges", cancellationToken);

        await Task.WhenAll(tokensTask, challengesTask);

        using var tokensResponse = await tokensTask;
        using var challengesResponse = await challengesTask;

        await Assert.That(tokensResponse).IsOk();
        await Assert.That(challengesResponse).IsOk();

        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var progressCount = await earthDb.PlayerSeasonProgresses
            .CountAsync(progress => progress.ProfileId == _fixture.ProfileId && progress.SeasonId == seeded.SeasonId, cancellationToken);
        var notificationCount = await earthDb.Tokens
            .OfType<NewSeasonNotificationTokenEF>()
            .CountAsync(token => token.ProfileId == _fixture.ProfileId && token.SeasonId == seeded.SeasonId, cancellationToken);
        var ftueCount = await earthDb.Tokens
            .OfType<FTUESeasonsTokenEF>()
            .CountAsync(token => token.ProfileId == _fixture.ProfileId && token.SeasonId == seeded.SeasonId, cancellationToken);

        await Assert.That(progressCount).IsEqualTo(1);
        await Assert.That(notificationCount).IsEqualTo(1);
        await Assert.That(ftueCount).IsEqualTo(1);
    }

    [Test, NotInParallel]
    public async Task Seasons_OfflineAcrossMultipleSeasons_OnlyNewestSeasonNotified(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);

        var seasonA = await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // Player sees Season A and leaves its notification token unredeemed
        var (tokensA, _) = await GetTokensAsync(client, cancellationToken);
        await Assert.That(tokensA.Any(token => token.ClientType == "8_h9i_a" && token.ClientProperties["seasonId"]?.GetValue<string>() == seasonA.SeasonId.ToString())).IsTrue();

        // While player is offline: Season A ends -> Season B starts & ends -> Season C starts
        await helper.DeactivateSeasonAsync(seasonA.SeasonId, cancellationToken);
        var seasonB = await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);
        await helper.DeactivateSeasonAsync(seasonB.SeasonId, cancellationToken);
        var seasonC = await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        // Player returns online: should ONLY receive Season C notification (A cleaned up, B never emitted)
        var (tokensC, _) = await GetTokensAsync(client, cancellationToken);
        var notifications = tokensC.Where(token => token.ClientType == "8_h9i_a").ToList();

        await Assert.That(notifications.Count).IsEqualTo(1);
        await Assert.That(notifications[0].ClientProperties["seasonId"]?.GetValue<string>()).IsEqualTo(seasonC.SeasonId.ToString());
    }

    [Test, NotInParallel]
    public async Task Seasons_OfflineWithUnredeemedHelpPopup_RetargetsToNewestSeason(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);

        var seasonA = await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // Player sees Season A and leaves FTUE_SEASONS (help popup) unredeemed
        var (tokensA, _) = await GetTokensAsync(client, cancellationToken);
        await Assert.That(tokensA.Any(token => token.ClientType == "0094tla" && token.ClientProperties["seasonId"]?.GetValue<string>() == seasonA.SeasonId.ToString())).IsTrue();

        // Season A ends and Season C starts while offline
        await helper.DeactivateSeasonAsync(seasonA.SeasonId, cancellationToken);
        var seasonC = await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        var (tokensC, _) = await GetTokensAsync(client, cancellationToken);
        var ftueTokens = tokensC.Where(token => token.ClientType == "0094tla").ToList();

        await Assert.That(ftueTokens.Count).IsEqualTo(1);
        await Assert.That(ftueTokens[0].ClientProperties["seasonId"]?.GetValue<string>()).IsEqualTo(seasonC.SeasonId.ToString());
    }

    [Test, NotInParallel]
    public async Task Seasons_NoActiveSeason_CleansUpStaleNotifications(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);

        var seasonA = await helper.SeedSimpleSeasonAsync(isActive: true, cancellationToken: cancellationToken);
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        var (tokensA, _) = await GetTokensAsync(client, cancellationToken);
        await Assert.That(tokensA.Any(token => token.ClientType == "8_h9i_a")).IsTrue();

        // Deactivate all seasons
        await helper.DeactivateAllSeasonsAsync(cancellationToken);

        var (tokensAfter, _) = await GetTokensAsync(client, cancellationToken);
        await Assert.That(tokensAfter.Any(token => token.ClientType == "8_h9i_a")).IsFalse();
    }

    [Test, NotInParallel]
    public async Task Seasons_Tokens_ChallengeProgress_CoalescesAndFormatsWireProperties(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedSimpleSeasonAsync(isActive: true, rootThreshold: 3, cancellationToken: cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        using var selectResponse = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.RootChallengeId}", null, cancellationToken);
        await Assert.That(selectResponse).IsOk();

        // Also verify OOBE_SEASON_CHALLENGE_SELECTED token ("z3w7np") is returned via /player/tokens
        var (afterSelectTokens, _) = await GetTokensAsync(client, cancellationToken);
        var oobeToken = afterSelectTokens.FirstOrDefault(token => token.ClientType == "z3w7np");
        await Assert.That(oobeToken).IsNotNull();
        await Assert.That(oobeToken!.Lifetime).IsEqualTo("Transient");

        // Advance progress twice (0 -> 1 -> 2 out of 3) without redeeming in between
        await RedeemOneTappableAsync(client, 50.50, 14.50, cancellationToken);
        await RedeemOneTappableAsync(client, 50.51, 14.51, cancellationToken);

        var (tokens, _) = await GetTokensAsync(client, cancellationToken);
        var progressTokens = tokens
            .Where(token => token.ClientType == "challenge.progress"
                && token.ClientProperties["challengeid"]?.GetValue<string>() == seeded.RootChallengeId.ToString())
            .ToList();

        // Should coalesce into a single token preserving previouscount = 0 and currentcount = 2
        await Assert.That(progressTokens.Count).IsEqualTo(1);
        var progressToken = progressTokens[0];
        await Assert.That(progressToken.Lifetime).IsEqualTo("Transient");
        await Assert.That(progressToken.ClientProperties["challengereferenceid"]?.GetValue<string>()).IsEqualTo(seeded.RootChallengeId.ToString());
        await Assert.That(progressToken.ClientProperties["category"]?.GetValue<string>()).IsEqualTo("season");
        await Assert.That(progressToken.ClientProperties["previouscount"]?.GetValue<int>()).IsEqualTo(0);
        await Assert.That(progressToken.ClientProperties["currentcount"]?.GetValue<int>()).IsEqualTo(2);
        await Assert.That(progressToken.ClientProperties["totalthreshold"]?.GetValue<int>()).IsEqualTo(3);
        await Assert.That(progressToken.ClientProperties["percentcomplete"]?.GetValue<int>()).IsEqualTo(66);

        // Redeem progress token
        using var redeemProgress = await client.PostAsync($"/1/api/v1.1/player/tokens/{progressToken.TokenId}/redeem", null, cancellationToken);
        await Assert.That(redeemProgress).IsOk();
    }

    [Test, NotInParallel]
    public async Task Seasons_Tokens_MilestoneAndSeasonFinished_EmitAndRedeemCompleteTokens(CancellationToken cancellationToken)
    {
        await using var helper = new SeasonTestHelper(_fixture);
        await helper.ClearPlayerSeasonStateAsync(_fixture.ProfileId, cancellationToken);
        var seeded = await helper.SeedStandardDagSeasonAsync(isActive: true, cancellationToken: cancellationToken);

        // Pre-complete Node 1 so Node 2 (intermediate milestone, CraftItem Redstone Dust) is unlocked
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            earthDb.PlayerChallengeProgresses.Add(new PlayerChallengeProgressEF
            {
                ProfileId = _fixture.ProfileId,
                ChallengeId = seeded.Node1RootId,
                CurrentCount = 2,
                IsComplete = true,
                State = ChallengeStateEF.Completed,
                CompletedAt = DateTimeOffset.UtcNow,
            });
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // 1. Complete intermediate milestone (Node 2) -> should emit challenge.completed for Node 2 AND Slot 1 (milestone anchor)
        using var selectMilestone = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.Node2CraftMilestoneId}", null, cancellationToken);
        await Assert.That(selectMilestone).IsOk();

        await CraftAndCollectRedstoneAsync(client, cancellationToken);

        var (milestoneTokens, _) = await GetTokensAsync(client, cancellationToken);
        var slot1Id = SeasonTestHelper.GetSeasonSlotGuid(seeded.SeasonId, 1).ToString();

        var node2CompleteToken = milestoneTokens.FirstOrDefault(token =>
            token.ClientType == "challenge.completed"
            && token.ClientProperties["challengeid"]?.GetValue<string>() == seeded.Node2CraftMilestoneId.ToString());
        var slot1CompleteToken = milestoneTokens.FirstOrDefault(token =>
            token.ClientType == "challenge.completed"
            && token.ClientProperties["challengeid"]?.GetValue<string>() == slot1Id);

        await Assert.That(node2CompleteToken).IsNotNull();
        await Assert.That(node2CompleteToken!.Lifetime).IsEqualTo("Persistent");
        await Assert.That(node2CompleteToken.ClientProperties["expirationtimeutc"]?.GetValue<string>()).IsNotNull();

        await Assert.That(slot1CompleteToken).IsNotNull();
        await Assert.That(slot1CompleteToken!.Lifetime).IsEqualTo("Persistent");

        using var redeemSlot1 = await client.PostAsync($"/1/api/v1.1/player/tokens/{slot1CompleteToken.TokenId}/redeem", null, cancellationToken);
        await Assert.That(redeemSlot1).IsOk();

        // 2. Complete Node 4 -> auto-completes Capstone (Node 5) -> should emit challenge.completed for Node 5, Slot 2 (super prize), AND Slot 0 (season finished)
        using var selectNode4 = await client.PutAsync($"/1/api/v1.1/challenges/season/active/{seeded.Node4OrGatedId}", null, cancellationToken);
        await Assert.That(selectNode4).IsOk();

        await RedeemOneTappableAsync(client, 50.60, 14.60, cancellationToken);

        var (finishedTokens, _) = await GetTokensAsync(client, cancellationToken);
        var slot0Id = seeded.SeasonId.ToString();
        var slot2Id = SeasonTestHelper.GetSeasonSlotGuid(seeded.SeasonId, 2).ToString();

        var capstoneToken = finishedTokens.FirstOrDefault(token =>
            token.ClientType == "challenge.completed"
            && token.ClientProperties["challengeid"]?.GetValue<string>() == seeded.Node5CapstoneId.ToString());
        var slot2Token = finishedTokens.FirstOrDefault(token =>
            token.ClientType == "challenge.completed"
            && token.ClientProperties["challengeid"]?.GetValue<string>() == slot2Id);
        var slot0Token = finishedTokens.FirstOrDefault(token =>
            token.ClientType == "challenge.completed"
            && token.ClientProperties["challengeid"]?.GetValue<string>() == slot0Id);

        await Assert.That(capstoneToken).IsNotNull();
        await Assert.That(capstoneToken!.Lifetime).IsEqualTo("Persistent");
        await Assert.That(slot2Token).IsNotNull();
        await Assert.That(slot2Token!.Lifetime).IsEqualTo("Persistent");
        await Assert.That(slot0Token).IsNotNull();
        await Assert.That(slot0Token!.Lifetime).IsEqualTo("Persistent");

        // Redeem all three finished tokens
        foreach (var tokenId in new[] { capstoneToken.TokenId, slot2Token.TokenId, slot0Token.TokenId })
        {
            using var redeemResponse = await client.PostAsync($"/1/api/v1.1/player/tokens/{tokenId}/redeem", null, cancellationToken);
            await Assert.That(redeemResponse).IsOk();
        }
    }
}
