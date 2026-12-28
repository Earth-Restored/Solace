using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.WebPortal.Common.Features.Players;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    [Test, NotInParallel]
    public async Task Tutorial_LinearOobeProgression_SeedsTokensGrantsRewardsGatesDailyLoginAndGraduatesOnFreedom(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        try
        {
            await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, null, cancellationToken);
            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                await earthDb.Tokens
                    .Where(token => token.ProfileId == _fixture.ProfileId)
                    .ExecuteDeleteAsync(cancellationToken);

                await earthDb.Profiles
                    .Where(profile => profile.Id == _fixture.ProfileId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(profile => profile.TutorialSeeded, false)
                        .SetProperty(profile => profile.TutorialCompleted, false), cancellationToken);
            }

            // 1. First GET /player/tokens lazily seeds Milestone A tokens
            var (initialTokens, initialUpdates) = await GetTokensAsync(client, cancellationToken);
            await Assert.That(initialUpdates).IsNotNull();

            var starterKitToken = initialTokens.SingleOrDefault(token => token.ClientType == "s1zb6");
            await Assert.That(starterKitToken).IsNotNull();

            var fakeTappableTokens = initialTokens.Where(token => token.ClientType == "9g-wufa").ToList();
            await Assert.That(fakeTappableTokens.Count).IsEqualTo(3);
            await Assert.That(fakeTappableTokens.All(token => token.ClientProperties["icon"] is not null && token.ClientProperties["rarity"] is not null)).IsTrue();

            var challengesOobeToken = initialTokens.SingleOrDefault(token => token.ClientType == "_.mrrq");
            var challengesVisibleToken = initialTokens.SingleOrDefault(token => token.ClientType == "d455j.a");
            var fakeMapToken = initialTokens.SingleOrDefault(token => token.ClientType == "nb6z3ia");
            await Assert.That(challengesOobeToken).IsNotNull();
            await Assert.That(challengesVisibleToken).IsNotNull();
            await Assert.That(fakeMapToken).IsNotNull();
            await Assert.That(initialTokens.Any(token => token.ClientType == "ll5adl")).IsFalse();

            // 2. While OOBE is active, GET /challenges must NOT initialize Daily Login (SignIn)
            var oobeChallengesJson = await GetChallengesJsonAsync(client, cancellationToken);
            var oobeChallenges = ((oobeChallengesJson["result"] ?? oobeChallengesJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
            await Assert.That(oobeChallenges).IsNotNull();
            var hasSignInDuringOobe = oobeChallenges!.Any(entry =>
                entry.Value is JsonObject rec
                && string.Equals((rec["duration"] ?? rec["Duration"])?.GetValue<string>(), "SignIn", StringComparison.OrdinalIgnoreCase));
            await Assert.That(hasSignInDuringOobe).IsFalse();

            // 3. Redeem starter kit -> grants OOBE crystal & tools
            int crystalBefore;
            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                crystalBefore = await earthDb.StackableItems
                    .AsNoTracking()
                    .Where(item => item.ProfileId == _fixture.ProfileId && item.ItemId == TutorialTokenSeeder.AdventureCrystalOobeId)
                    .Select(item => item.Count)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            using (var starterResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{starterKitToken!.TokenId}/redeem", null, cancellationToken))
            {
                await Assert.That(starterResp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var crystalAfter = await earthDb.StackableItems
                    .AsNoTracking()
                    .Where(item => item.ProfileId == _fixture.ProfileId && item.ItemId == TutorialTokenSeeder.AdventureCrystalOobeId)
                    .Select(item => item.Count)
                    .FirstOrDefaultAsync(cancellationToken);
                await Assert.That(crystalAfter).IsEqualTo(crystalBefore + 1);
            }

            // 4. Redeem all 3 fake tappables -> progresses tappable collection objective
            foreach (var tappableToken in fakeTappableTokens)
            {
                using var resp = await client.PostAsync($"/1/api/v1.1/player/tokens/{tappableToken.TokenId}/redeem", null, cancellationToken);
                await Assert.That(resp).IsOk();
            }

            // 5. Redeem OobeChallenges -> deletes OobeChallengesVisible as well
            using (var chalResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{challengesOobeToken!.TokenId}/redeem", null, cancellationToken))
            {
                await Assert.That(chalResp).IsOk();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var visibleStillExists = await earthDb.Tokens
                    .OfType<TutorialTokenEF>()
                    .AnyAsync(token => token.ProfileId == _fixture.ProfileId && token.Kind == TutorialTokenKindEF.OobeChallengesVisible, cancellationToken);
                await Assert.That(visibleStillExists).IsFalse();
            }

            // 6. Redeem OobeFakeMap -> creates OobeFreedom dynamically
            using (var fakeMapResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{fakeMapToken!.TokenId}/redeem", null, cancellationToken))
            {
                await Assert.That(fakeMapResp).IsOk();
            }

            var (afterFakeMapTokens, _) = await GetTokensAsync(client, cancellationToken);
            var freedomToken = afterFakeMapTokens.SingleOrDefault(token => token.ClientType == "ll5adl");
            await Assert.That(freedomToken).IsNotNull();

            // 7. Redeem OobeFreedom -> marks TutorialCompleted = true and signals challenges stream update
            using (var freedomResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{freedomToken!.TokenId}/redeem", null, cancellationToken))
            {
                await Assert.That(freedomResp).IsOk();
                var freedomJson = await freedomResp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
                var freedomUpdates = (freedomJson?["updates"] ?? freedomJson?["Updates"]) as JsonObject;
                await Assert.That(freedomUpdates).IsNotNull();
                await Assert.That(freedomUpdates!["challenges"] ?? freedomUpdates["Challenges"]).IsNotNull();
            }

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var completed = await earthDb.Profiles
                    .AsNoTracking()
                    .Where(profile => profile.Id == _fixture.ProfileId)
                    .Select(profile => profile.TutorialCompleted)
                    .FirstAsync(cancellationToken);
                await Assert.That(completed).IsTrue();
            }

            // 8. GET /player/tokens alone must NOT create Daily Login tokens before GET /challenges
            var (tokensBeforeChallenges, _) = await GetTokensAsync(client, cancellationToken);
            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var signInBefore = await earthDb.PlayerChallengeAssignments
                    .AnyAsync(a => a.ProfileId == _fixture.ProfileId && a.Duration == ChallengeDurationEF.SignIn, cancellationToken);
                await Assert.That(signInBefore).IsFalse();
            }

            // 9. GET /challenges now initializes the 7-day Daily Login board and issues Day 1's ChallengeCompleteToken
            var postOobeChallengesJson = await GetChallengesJsonAsync(client, cancellationToken);
            var postOobeChallenges = ((postOobeChallengesJson["result"] ?? postOobeChallengesJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
            var signInCount = postOobeChallenges!.Count(entry =>
                entry.Value is JsonObject rec
                && string.Equals((rec["duration"] ?? rec["Duration"])?.GetValue<string>(), "SignIn", StringComparison.OrdinalIgnoreCase));
            await Assert.That(signInCount).IsEqualTo(8);

            var (tokensAfterChallenges, _) = await GetTokensAsync(client, cancellationToken);
            var day1CompleteToken = tokensAfterChallenges.FirstOrDefault(token => token.ClientType == "challenge.completed");
            await Assert.That(day1CompleteToken).IsNotNull();
        }
        finally
        {
            await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, null, cancellationToken);
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            await earthDb.Tokens
                .OfType<TutorialTokenEF>()
                .Where(token => token.ProfileId == _fixture.ProfileId)
                .ExecuteDeleteAsync(cancellationToken);
            await earthDb.Profiles
                .Where(profile => profile.Id == _fixture.ProfileId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(profile => profile.TutorialSeeded, true)
                    .SetProperty(profile => profile.TutorialCompleted, true), cancellationToken);
        }
    }

    [Test, NotInParallel(["tokens", "inventory", "profile_rubies"])]
    public async Task Tutorial_FtueGifts_CraftingAndSmelting_GrantStarterMaterialsAndRubies(CancellationToken cancellationToken)
    {
        Guid craftingGiftId;
        Guid smeltingGiftId;
        int rubiesBefore;
        int cobbleBefore;
        int sandBefore;

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            rubiesBefore = profile.Rubies.Earned;

            cobbleBefore = await earthDb.StackableItems
                .AsNoTracking()
                .Where(item => item.ProfileId == _fixture.ProfileId && item.ItemId == TutorialTokenSeeder.CobblestoneId)
                .Select(item => item.Count)
                .FirstOrDefaultAsync(cancellationToken);

            sandBefore = await earthDb.StackableItems
                .AsNoTracking()
                .Where(item => item.ProfileId == _fixture.ProfileId && item.ItemId == TutorialTokenSeeder.SandId)
                .Select(item => item.Count)
                .FirstOrDefaultAsync(cancellationToken);

            var seeded = TutorialTokenSeeder.CreateMilestoneATokens(_fixture.ProfileId);
            var craftingGift = seeded.Single(t => t.Kind == TutorialTokenKindEF.FtueCraftingGift);
            var smeltingGift = seeded.Single(t => t.Kind == TutorialTokenKindEF.FtueSmeltingGift);

            earthDb.Tokens.AddRange(craftingGift, smeltingGift);
            await earthDb.SaveChangesAsync(cancellationToken);

            craftingGiftId = craftingGift.TokenId;
            smeltingGiftId = smeltingGift.TokenId;
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        using (var craftResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{craftingGiftId}/redeem", null, cancellationToken))
        {
            await Assert.That(craftResp).IsOk();
        }

        using (var smeltResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{smeltingGiftId}/redeem", null, cancellationToken))
        {
            await Assert.That(smeltResp).IsOk();
        }

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(p => p.Id == _fixture.ProfileId, cancellationToken);
            await Assert.That(profile.Rubies.Earned).IsEqualTo(rubiesBefore + 20);

            var cobbleAfter = await earthDb.StackableItems
                .AsNoTracking()
                .Where(item => item.ProfileId == _fixture.ProfileId && item.ItemId == TutorialTokenSeeder.CobblestoneId)
                .Select(item => item.Count)
                .FirstOrDefaultAsync(cancellationToken);
            await Assert.That(cobbleAfter).IsEqualTo(cobbleBefore + 3);

            var sandAfter = await earthDb.StackableItems
                .AsNoTracking()
                .Where(item => item.ProfileId == _fixture.ProfileId && item.ItemId == TutorialTokenSeeder.SandId)
                .Select(item => item.Count)
                .FirstOrDefaultAsync(cancellationToken);
            await Assert.That(sandAfter).IsEqualTo(sandBefore + 5);

            var remaining = await earthDb.Tokens.AnyAsync(t => t.TokenId == craftingGiftId || t.TokenId == smeltingGiftId, cancellationToken);
            await Assert.That(remaining).IsFalse();
        }
    }

    [Test]
    public async Task Tutorial_FeatureFlags_EnablesAllOobeFlags(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        using var response = await client.GetAsync("/1/api/v1.1/features", cancellationToken);

        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var result = (json?["result"] ?? json?["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        string[] expectedTrueFlags =
        [
            "adventure_oobe_enabled",
            "tappable_oobe_enabled",
            "map_permission_oobe_enabled",
            "journal_oobe_enabled",
            "freedom_oobe_enabled",
            "challenge_oobe_enabled",
            "daily_login_enabled",
        ];

        foreach (var flag in expectedTrueFlags)
        {
            await Assert.That(result![flag]?.GetValue<bool>()).IsTrue();
        }
    }

    [Test, NotInParallel]
    public async Task Tutorial_WebPortalEndpoint_ResetAndCompleteUpdateStatusAndTokens(CancellationToken cancellationToken)
    {
        using var webPortalClient = await CreateAuthenticatedWebPortalClientAsync(cancellationToken);

        try
        {
            // Reset tutorial (requires ManagePlayers — owner account has it)
            using (var resetResp = await webPortalClient.PostAsJsonAsync(
                $"/api/players/{_fixture.ProfileId}/tutorial",
                new UpdatePlayerTutorialCommand(TutorialAction.Reset),
                cancellationToken))
            {
                await Assert.That(resetResp).IsOk();
            }

            var afterReset = await webPortalClient.GetFromJsonAsync<PlayerDto>($"/api/players/{_fixture.ProfileId}", cancellationToken);
            await Assert.That(afterReset).IsNotNull();
            await Assert.That(afterReset!.TutorialSeeded).IsTrue();
            await Assert.That(afterReset.TutorialCompleted).IsFalse();
            await Assert.That(afterReset.RemainingOobeTokenCount).IsGreaterThan(0);

            // Complete / skip tutorial
            using (var completeResp = await webPortalClient.PostAsJsonAsync(
                $"/api/players/{_fixture.ProfileId}/tutorial",
                new UpdatePlayerTutorialCommand(TutorialAction.Complete),
                cancellationToken))
            {
                await Assert.That(completeResp).IsOk();
            }

            var afterComplete = await webPortalClient.GetFromJsonAsync<PlayerDto>($"/api/players/{_fixture.ProfileId}", cancellationToken);
            await Assert.That(afterComplete).IsNotNull();
            await Assert.That(afterComplete!.TutorialSeeded).IsTrue();
            await Assert.That(afterComplete.TutorialCompleted).IsTrue();
            await Assert.That(afterComplete.RemainingOobeTokenCount).IsEqualTo(0);
        }
        finally
        {
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            await earthDb.Tokens
                .OfType<TutorialTokenEF>()
                .Where(token => token.ProfileId == _fixture.ProfileId)
                .ExecuteDeleteAsync(cancellationToken);
            await earthDb.Profiles
                .Where(profile => profile.Id == _fixture.ProfileId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(profile => profile.TutorialSeeded, true)
                    .SetProperty(profile => profile.TutorialCompleted, true), cancellationToken);
        }
    }
}
