using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;
using Solace.WebPortal.Common.Features.Catalog;
using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private static readonly Guid[] ChickenCatalogItemIds =
    [
        Guid.Parse("bc372a72-d2d7-0bb8-12d0-8dea6635b6e4"),
        Guid.Parse("6a105892-0863-3dcf-7482-7c7720597caa"),
        Guid.Parse("ba6b6909-b76c-8034-fec8-059a7a18ead9"),
        Guid.Parse("e4b00fc1-9143-00ed-e930-8c1c09c35d63"),
        Guid.Parse("7535d81e-c960-28f2-d3ca-d1fd7b813c34"),
    ];

    private async Task NotifyChallengesDataUpdatedAsync(CancellationToken cancellationToken = default)
    {
        await _fixture.EventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
        await Task.Delay(100, cancellationToken);
    }

    private async Task ClearPlayerJournalChallengeStateAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        await earthDb.PlayerChallengeProgresses
            .Where(progress => progress.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.JournalEntries
            .Where(entry => entry.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<ChallengeProgressTokenEF>()
            .Where(token => token.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<ChallengeCompleteTokenEF>()
            .Where(token => token.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.ActivityLogs
            .OfType<ChallengeCompletedEntryEF>()
            .Where(entry => entry.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<HttpClient> CreateAuthenticatedWebPortalClientAsync(CancellationToken cancellationToken = default)
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = false,
        };

        var client = new HttpClient(handler)
        {
            BaseAddress = _fixture.WebPortalClient.BaseAddress,
        };

        using var loginPageResponse = await client.GetAsync("/Account/Login", cancellationToken);
        await Assert.That(loginPageResponse).IsOk();
        var loginHtml = await loginPageResponse.Content.ReadAsStringAsync(cancellationToken);
        var antiforgeryToken = ExtractInputValue(loginHtml, "__RequestVerificationToken");

        using var form = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("_handler", "login"),
            new KeyValuePair<string, string>("Input.Email", IntegrationTestsFixture.AccountEmail),
            new KeyValuePair<string, string>("Input.Password", IntegrationTestsFixture.AccountPassword),
            new KeyValuePair<string, string>("Input.RememberMe", "false"),
            new KeyValuePair<string, string>("__RequestVerificationToken", antiforgeryToken),
        ]);

        using var loginPostResponse = await client.PostAsync("/Account/Login", form, cancellationToken);
        await Assert.That(loginPostResponse.StatusCode).IsEqualTo(HttpStatusCode.Found);

        return client;
    }

    [Test, NotInParallel]
    public async Task JournalChallenges_SeededDefaults_ReturnedWithCareerDurationAndResourcePackTranslations(CancellationToken cancellationToken)
    {
        await ClearPlayerJournalChallengeStateAsync(_fixture.ProfileId, cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var json = await GetChallengesJsonAsync(client, cancellationToken);

        var result = (json["result"] ?? json["Result"]) as JsonObject;
        var challenges = (result!["challenges"] ?? result["Challenges"]) as JsonObject;
        await Assert.That(challenges).IsNotNull();

        var journalByCategory = new Dictionary<string, (Guid Id, JsonObject Record)>(StringComparer.Ordinal);
        foreach (var (key, node) in challenges!)
        {
            if (node is JsonObject record
                && string.Equals((record["type"] ?? record["Type"])?.GetValue<string>(), "Journal", StringComparison.OrdinalIgnoreCase))
            {
                var category = (record["category"] ?? record["Category"])?.GetValue<string>() ?? string.Empty;
                journalByCategory[category] = (Guid.Parse(key), record);
            }
        }

        string[] expectedCategories = ["chicken", "sheep", "pig", "cow", "rabbit"];
        foreach (var expectedCategory in expectedCategories)
        {
            await Assert.That(journalByCategory.ContainsKey(expectedCategory)).IsTrue();
            var (challengeId, record) = journalByCategory[expectedCategory];

            await Assert.That((record["duration"] ?? record["Duration"])?.GetValue<string>()).IsEqualTo("Career");
            await Assert.That((record["totalThreshold"] ?? record["TotalThreshold"])?.GetValue<int>()).IsEqualTo(5);
            await Assert.That((record["currentCount"] ?? record["CurrentCount"])?.GetValue<int>()).IsEqualTo(0);
            await Assert.That((record["state"] ?? record["State"])?.GetValue<string>()).IsEqualTo("Active");
            await Assert.That((record["isComplete"] ?? record["IsComplete"])?.GetValue<bool>()).IsFalse();
            await Assert.That(record.ContainsKey("endTimeUtc")).IsFalse();
            await Assert.That(record.ContainsKey("EndTimeUtc")).IsFalse();

            var rewards = (record["rewards"] ?? record["Rewards"]) as JsonObject;
            await Assert.That(rewards).IsNotNull();
            await Assert.That((rewards!["experiencePoints"] ?? rewards["ExperiencePoints"])?.GetValue<int>()).IsEqualTo(100);

            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            var keys = new[]
            {
                $"challenge_{challengeId}.title",
                $"challenge_{challengeId}.desc.single",
                $"challenge_{challengeId}.desc.multiple",
            };

            var translations = await earthDb.ResourcePackTranslations
                .AsNoTracking()
                .Where(t => t.Language == "en_US" && keys.Contains(t.Key))
                .ToListAsync(cancellationToken);

            await Assert.That(translations.Count).IsEqualTo(3);
        }

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var history = await earthDb.SeedingHistory
                .AsNoTracking()
                .FirstOrDefaultAsync(h => h.Key == "ChallengesData", cancellationToken);

            await Assert.That(history).IsNotNull();
            await Assert.That(history!.Version).IsEqualTo(new Version(1, 1, 0));
        }
    }

    [Test, NotInParallel]
    public async Task JournalChallenges_BackfillProgressAndCompletion_IssuesTokensRewardsAndActivityLog(CancellationToken cancellationToken)
    {
        await ClearPlayerJournalChallengeStateAsync(_fixture.ProfileId, cancellationToken);

        Guid chickenChallengeId;
        int initialXp;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            chickenChallengeId = await earthDb.Challenges
                .AsNoTracking()
                .Where(c => c.Type == ChallengeTypeEF.Journal && c.CategoryKey == "chicken")
                .Select(c => c.Id)
                .FirstAsync(cancellationToken);

            initialXp = await earthDb.Profiles
                .AsNoTracking()
                .Where(p => p.Id == _fixture.ProfileId)
                .Select(p => p.Experience)
                .FirstAsync(cancellationToken);

            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < 3; i++)
            {
                earthDb.JournalEntries.Add(new ItemJournalEntryEF
                {
                    ProfileId = _fixture.ProfileId,
                    ItemId = ChickenCatalogItemIds[i],
                    FirstSeen = now,
                    LastSeen = now,
                    AmountCollected = 1,
                });
            }

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // First fetch backfills 3/5 and emits a journal ChallengeProgressToken
        var json1 = await GetChallengesJsonAsync(client, cancellationToken);
        var challenges1 = ((json1["result"] ?? json1["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var chicken1 = challenges1![chickenChallengeId.ToString()] as JsonObject;

        await Assert.That(chicken1).IsNotNull();
        await Assert.That((chicken1!["currentCount"] ?? chicken1["CurrentCount"])?.GetValue<int>()).IsEqualTo(3);
        await Assert.That((chicken1["percentComplete"] ?? chicken1["PercentComplete"])?.GetValue<int>()).IsEqualTo(60);
        await Assert.That((chicken1["state"] ?? chicken1["State"])?.GetValue<string>()).IsEqualTo("Active");
        await Assert.That((chicken1["isComplete"] ?? chicken1["IsComplete"])?.GetValue<bool>()).IsFalse();

        var (tokens1, _) = await GetTokensAsync(client, cancellationToken);
        var wireProgressToken = tokens1.FirstOrDefault(t =>
            t.ClientType == "challenge.progress"
            && string.Equals(t.ClientProperties["challengeid"]?.GetValue<string>(), chickenChallengeId.ToString(), StringComparison.OrdinalIgnoreCase));

        await Assert.That(wireProgressToken).IsNotNull();
        await Assert.That(wireProgressToken!.Lifetime).IsEqualTo("Transient");
        await Assert.That(wireProgressToken.ClientProperties["category"]?.GetValue<string>()).IsEqualTo("journal");
        await Assert.That(wireProgressToken.ClientProperties["previouscount"]?.GetValue<int>()).IsEqualTo(0);
        await Assert.That(wireProgressToken.ClientProperties["currentcount"]?.GetValue<int>()).IsEqualTo(3);
        await Assert.That(wireProgressToken.ClientProperties["totalthreshold"]?.GetValue<int>()).IsEqualTo(5);
        await Assert.That(wireProgressToken.ClientProperties["percentcomplete"]?.GetValue<int>()).IsEqualTo(60);

        // Add the remaining 2 distinct chicken variants (total 5)
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var now = DateTimeOffset.UtcNow;
            earthDb.JournalEntries.Add(new ItemJournalEntryEF
            {
                ProfileId = _fixture.ProfileId,
                ItemId = ChickenCatalogItemIds[3],
                FirstSeen = now,
                LastSeen = now,
                AmountCollected = 1,
            });
            earthDb.JournalEntries.Add(new ItemJournalEntryEF
            {
                ProfileId = _fixture.ProfileId,
                ItemId = ChickenCatalogItemIds[4],
                FirstSeen = now,
                LastSeen = now,
                AmountCollected = 1,
            });
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        var json2 = await GetChallengesJsonAsync(client, cancellationToken);
        var challenges2 = ((json2["result"] ?? json2["Result"]) as JsonObject)!["challenges"] as JsonObject;
        var chicken2 = challenges2![chickenChallengeId.ToString()] as JsonObject;

        await Assert.That((chicken2!["currentCount"] ?? chicken2["CurrentCount"])?.GetValue<int>()).IsEqualTo(5);
        await Assert.That((chicken2["percentComplete"] ?? chicken2["PercentComplete"])?.GetValue<int>()).IsEqualTo(100);
        await Assert.That((chicken2["state"] ?? chicken2["State"])?.GetValue<string>()).IsEqualTo("Completed");
        await Assert.That((chicken2["isComplete"] ?? chicken2["IsComplete"])?.GetValue<bool>()).IsTrue();

        Guid completeTokenId;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var newXp = await earthDb.Profiles
                .AsNoTracking()
                .Where(p => p.Id == _fixture.ProfileId)
                .Select(p => p.Experience)
                .FirstAsync(cancellationToken);
            await Assert.That(newXp).IsEqualTo(initialXp + 100);

            var activityEntry = await earthDb.ActivityLogs
                .OfType<ChallengeCompletedEntryEF>()
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.ProfileId == _fixture.ProfileId && e.ChallengeId == chickenChallengeId, cancellationToken);
            await Assert.That(activityEntry).IsNotNull();
            await Assert.That(activityEntry!.Duration).IsEqualTo(ChallengeDurationEF.Career);
            await Assert.That(activityEntry.IsFinalSeasonChallenge).IsNull();

            var progressToken = await earthDb.Tokens
                .OfType<ChallengeProgressTokenEF>()
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.ProfileId == _fixture.ProfileId && t.ChallengeId == chickenChallengeId, cancellationToken);
            await Assert.That(progressToken).IsNotNull();
            await Assert.That(progressToken!.Category).IsEqualTo(ChallengeCategoryEF.Journal);
            await Assert.That(progressToken.PreviousCount).IsEqualTo(0);
            await Assert.That(progressToken.CurrentCount).IsEqualTo(5);

            var completeToken = await earthDb.Tokens
                .OfType<ChallengeCompleteTokenEF>()
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.ProfileId == _fixture.ProfileId && t.ChallengeId == chickenChallengeId, cancellationToken);
            await Assert.That(completeToken).IsNotNull();
            await Assert.That(completeToken!.ExpirationTime).IsNull();
            completeTokenId = completeToken.TokenId;
        }

        // Redeem ChallengeCompleteToken and verify matching ChallengeProgressToken is cleaned up
        using (var redeemResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{completeTokenId}/redeem", null, cancellationToken))
        {
            await Assert.That(redeemResp).IsOk();
        }

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var remainingProgressTokens = await earthDb.Tokens
                .OfType<ChallengeProgressTokenEF>()
                .CountAsync(t => t.ProfileId == _fixture.ProfileId && t.ChallengeId == chickenChallengeId, cancellationToken);
            await Assert.That(remainingProgressTokens).IsEqualTo(0);
        }
    }

    [Test, NotInParallel]
    public async Task JournalChallenges_UnlockViaCraftingReward_ProgressesAndDeduplicatesThroughUnifiedTracker(CancellationToken cancellationToken)
    {
        await ClearPlayerJournalChallengeStateAsync(_fixture.ProfileId, cancellationToken);

        var customChallenge1Id = Guid.CreateVersion7();
        var customChallenge2Id = Guid.CreateVersion7();

        try
        {
            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                earthDb.Challenges.Add(new ChallengeDefinitionEF
                {
                    Id = customChallenge1Id,
                    SeasonId = null,
                    Category = ChallengeCategoryEF.Journal,
                    Duration = ChallengeDurationEF.Career,
                    Type = ChallengeTypeEF.Journal,
                    CategoryKey = "natural blocks",
                    IsEnabled = true,
                    Order = 10,
                    TotalThreshold = 1,
                    ObjectiveType = ObjectiveTypeEF.JournalItemUnlocked,
                    Rewards = new Rewards(Rubies: 0, ExperiencePoints: 50, Level: null, Items: [], Buildplates: [], Challenges: [], PersonaItems: []),
                });

                earthDb.Challenges.Add(new ChallengeDefinitionEF
                {
                    Id = customChallenge2Id,
                    SeasonId = null,
                    Category = ChallengeCategoryEF.Journal,
                    Duration = ChallengeDurationEF.Career,
                    Type = ChallengeTypeEF.Journal,
                    CategoryKey = "natural blocks",
                    IsEnabled = true,
                    Order = 11,
                    TotalThreshold = 2,
                    ObjectiveType = ObjectiveTypeEF.JournalItemUnlocked,
                    Rewards = new Rewards(Rubies: 0, ExperiencePoints: 75, Level: null, Items: [], Buildplates: [], Challenges: [], PersonaItems: []),
                });

                await earthDb.SaveChangesAsync(cancellationToken);
            }

            await NotifyChallengesDataUpdatedAsync(cancellationToken);

            using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

            // First craft unlocks Redstone Dust (in "natural blocks" journal group)
            await CraftAndCollectRedstoneAsync(client, cancellationToken);

            var (craftTokens, _) = await GetTokensAsync(client, cancellationToken);

            var wireComplete1 = craftTokens.FirstOrDefault(t =>
                t.ClientType == "challenge.completed"
                && string.Equals(t.ClientProperties["challengeid"]?.GetValue<string>(), customChallenge1Id.ToString(), StringComparison.OrdinalIgnoreCase));
            await Assert.That(wireComplete1).IsNotNull();
            await Assert.That(wireComplete1!.Lifetime).IsEqualTo("Persistent");
            await Assert.That(wireComplete1.ClientProperties.ContainsKey("expirationtimeutc")).IsFalse();

            var wireProgress1 = craftTokens.FirstOrDefault(t =>
                t.ClientType == "challenge.progress"
                && string.Equals(t.ClientProperties["challengeid"]?.GetValue<string>(), customChallenge1Id.ToString(), StringComparison.OrdinalIgnoreCase));
            await Assert.That(wireProgress1).IsNotNull();
            await Assert.That(wireProgress1!.ClientProperties["category"]?.GetValue<string>()).IsEqualTo("journal");
            await Assert.That(wireProgress1.ClientProperties["currentcount"]?.GetValue<int>()).IsEqualTo(1);
            await Assert.That(wireProgress1.ClientProperties["totalthreshold"]?.GetValue<int>()).IsEqualTo(1);

            var wireProgress2 = craftTokens.FirstOrDefault(t =>
                t.ClientType == "challenge.progress"
                && string.Equals(t.ClientProperties["challengeid"]?.GetValue<string>(), customChallenge2Id.ToString(), StringComparison.OrdinalIgnoreCase));
            await Assert.That(wireProgress2).IsNotNull();
            await Assert.That(wireProgress2!.Lifetime).IsEqualTo("Transient");
            await Assert.That(wireProgress2.ClientProperties["category"]?.GetValue<string>()).IsEqualTo("journal");
            await Assert.That(wireProgress2.ClientProperties["previouscount"]?.GetValue<int>()).IsEqualTo(0);
            await Assert.That(wireProgress2.ClientProperties["currentcount"]?.GetValue<int>()).IsEqualTo(1);
            await Assert.That(wireProgress2.ClientProperties["totalthreshold"]?.GetValue<int>()).IsEqualTo(2);

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var p1 = await earthDb.PlayerChallengeProgresses
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.ProfileId == _fixture.ProfileId && p.ChallengeId == customChallenge1Id, cancellationToken);
                await Assert.That(p1).IsNotNull();
                await Assert.That(p1!.CurrentCount).IsEqualTo(1);
                await Assert.That(p1.IsComplete).IsTrue();

                var p2 = await earthDb.PlayerChallengeProgresses
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.ProfileId == _fixture.ProfileId && p.ChallengeId == customChallenge2Id, cancellationToken);
                await Assert.That(p2).IsNotNull();
                await Assert.That(p2!.CurrentCount).IsEqualTo(1);
                await Assert.That(p2.IsComplete).IsFalse();

                var complete1 = await earthDb.Tokens
                    .OfType<ChallengeCompleteTokenEF>()
                    .AnyAsync(t => t.ProfileId == _fixture.ProfileId && t.ChallengeId == customChallenge1Id, cancellationToken);
                await Assert.That(complete1).IsTrue();

                var progress2 = await earthDb.Tokens
                    .OfType<ChallengeProgressTokenEF>()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(t => t.ProfileId == _fixture.ProfileId && t.ChallengeId == customChallenge2Id, cancellationToken);
                await Assert.That(progress2).IsNotNull();
                await Assert.That(progress2!.Category).IsEqualTo(ChallengeCategoryEF.Journal);
                await Assert.That(progress2.CurrentCount).IsEqualTo(1);
            }

            // Crafting the exact same item again must NOT increment customChallenge2 past 1/2
            await CraftAndCollectRedstoneAsync(client, cancellationToken);

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var p2AfterDuplicate = await earthDb.PlayerChallengeProgresses
                    .AsNoTracking()
                    .FirstAsync(p => p.ProfileId == _fixture.ProfileId && p.ChallengeId == customChallenge2Id, cancellationToken);
                await Assert.That(p2AfterDuplicate.CurrentCount).IsEqualTo(1);
                await Assert.That(p2AfterDuplicate.IsComplete).IsFalse();
            }
        }
        finally
        {
            await ClearPlayerJournalChallengeStateAsync(_fixture.ProfileId, cancellationToken);
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            await earthDb.Challenges
                .Where(c => c.Id == customChallenge1Id || c.Id == customChallenge2Id)
                .ExecuteDeleteAsync(cancellationToken);
            await NotifyChallengesDataUpdatedAsync(cancellationToken);
        }
    }

    [Test, NotInParallel]
    public async Task JournalChallenges_WebPortalEndpoints_CatalogCrudAndUnifiedVersion(CancellationToken cancellationToken)
    {
        using var webPortalClient = await CreateAuthenticatedWebPortalClientAsync(cancellationToken);

        // 1. Journal groups derived from items.json journalEntry.group
        var groups = await webPortalClient.GetFromJsonAsync<List<JournalGroupDto>>("/api/catalog/journal-groups", cancellationToken);
        await Assert.That(groups).IsNotNull();
        var chickenGroup = groups!.FirstOrDefault(g => string.Equals(g.Name, "chicken", StringComparison.Ordinal));
        await Assert.That(chickenGroup).IsNotNull();
        await Assert.That(chickenGroup!.ItemCount).IsGreaterThanOrEqualTo(5);
        await Assert.That(groups.Any(g => string.Equals(g.Name, "food", StringComparison.Ordinal))).IsTrue();

        // 2. Unified challenges data version
        var versionInfo = await webPortalClient.GetFromJsonAsync<ChallengesVersionInfo>("/api/challenges/data/version", cancellationToken);
        await Assert.That(versionInfo).IsNotNull();
        await Assert.That(versionInfo!.AvailableVersion).IsEqualTo(new Version(1, 1, 0));
        await Assert.That(versionInfo.CurrentVersion).IsEqualTo(new Version(1, 1, 0));

        // 3. List seeded journal challenges
        var initialList = await webPortalClient.GetFromJsonAsync<List<JournalChallengeDto>>("/api/challenges/journal", cancellationToken);
        await Assert.That(initialList).IsNotNull();
        await Assert.That(initialList!.Count).IsGreaterThanOrEqualTo(5);

        Guid? createdId = null;
        try
        {
            // 4. Create custom journal challenge
            var createCmd = new SaveJournalChallengeCommand(
                Category: "Food",
                Order: 3,
                TotalThreshold: 2,
                IsEnabled: true,
                Translations: new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal)
                {
                    ["en_US"] = new("Foodie", "Collect 1 food item", "Collect %d food items"),
                },
                Rewards: new SeasonRewardsDto(Rubies: 5, ExperiencePoints: 250, Level: null, Items: [], Buildplates: [], PersonaItems: [])
            );

            using var createResp = await webPortalClient.PostAsJsonAsync("/api/challenges/journal", createCmd, cancellationToken);
            await Assert.That(createResp).IsOk();
            var created = await createResp.Content.ReadFromJsonAsync<JournalChallengeDto>(cancellationToken);
            await Assert.That(created).IsNotNull();
            createdId = created!.Id;
            await Assert.That(created.Category).IsEqualTo("food");
            await Assert.That(created.TotalThreshold).IsEqualTo(2);
            await Assert.That(created.Translations["en_US"].Title).IsEqualTo("Foodie");

            // Allow event bus invalidation to propagate to ApiServer
            await Task.Delay(150, cancellationToken);

            // Verify ApiServer returns the newly created custom-GUID challenge
            using var apiClient = await CreateAuthenticatedApiClientAsync(cancellationToken);
            var challengesJson = await GetChallengesJsonAsync(apiClient, cancellationToken);
            var challengesObj = ((challengesJson["result"] ?? challengesJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
            await Assert.That(challengesObj!.ContainsKey(createdId.Value.ToString())).IsTrue();

            // 5. Update custom journal challenge
            var updateCmd = createCmd with
            {
                TotalThreshold = 1,
                Translations = new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal)
                {
                    ["en_US"] = new("Master Foodie", "Collect 1 food item", null),
                },
            };

            using var updateResp = await webPortalClient.PutAsJsonAsync($"/api/challenges/journal/{createdId.Value}", updateCmd, cancellationToken);
            await Assert.That(updateResp).IsOk();
            var updated = await updateResp.Content.ReadFromJsonAsync<JournalChallengeDto>(cancellationToken);
            await Assert.That(updated).IsNotNull();
            await Assert.That(updated!.TotalThreshold).IsEqualTo(1);
            await Assert.That(updated.Translations["en_US"].Title).IsEqualTo("Master Foodie");

            // 6. Delete custom journal challenge and verify translation cleanup
            using var deleteResp = await webPortalClient.DeleteAsync($"/api/challenges/journal/{createdId.Value}", cancellationToken);
            await Assert.That(deleteResp).IsOk();

            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            var remainingTranslationCount = await earthDb.ResourcePackTranslations
                .CountAsync(t => t.Key == $"challenge_{createdId.Value}.title", cancellationToken);
            await Assert.That(remainingTranslationCount).IsEqualTo(0);

            createdId = null;
        }
        finally
        {
            if (createdId is { } idToDelete)
            {
                using var cleanupResp = await webPortalClient.DeleteAsync($"/api/challenges/journal/{idToDelete}", cancellationToken);
                _ = cleanupResp;
            }
        }
    }
}
