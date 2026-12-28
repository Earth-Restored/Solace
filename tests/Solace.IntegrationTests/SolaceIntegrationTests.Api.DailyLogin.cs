using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private static readonly Guid CommonAdventureCrystalItemId = Guid.Parse("4f16a053-4929-263a-c91a-29663e29df76");

    [Test, NotInParallel]
    public async Task DailyLogin_FirstLoginAndClaim_InitializesSevenDayBoardClampsCrystalsAndPreventsSameDayReissue(CancellationToken cancellationToken)
    {
        await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, null, cancellationToken);

        int initialRubies;
        int expectedDay1Rubies;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(profile => profile.Id == _fixture.ProfileId, cancellationToken);
            initialRubies = profile.Rubies.Earned;

            var day1Def = await earthDb.Challenges
                .AsNoTracking()
                .FirstAsync(challenge => challenge.Duration == ChallengeDurationEF.SignIn && challenge.Order == 1, cancellationToken);
            expectedDay1Rubies = day1Def.Rewards.Rubies;

            // Pre-fill Common Adventure Crystals to CrystalSlotCap (3) to verify clamping on claim
            var existingCrystal = await earthDb.StackableItems
                .AsTracking()
                .FirstOrDefaultAsync(item => item.ProfileId == _fixture.ProfileId && item.ItemId == CommonAdventureCrystalItemId, cancellationToken);
            if (existingCrystal is null)
            {
                earthDb.StackableItems.Add(new StackableItemEF(_fixture.ProfileId, CommonAdventureCrystalItemId, 3));
            }
            else
            {
                existingCrystal.Count = 3;
            }

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        // First GET /challenges lazily initializes Cycle 1 (Day 1) AND generates 3 Daily challenges,
        // ensuring challenge definitions arrive on the client before Day 1's ChallengeCompleteToken.
        var challengesJson = await GetChallengesJsonAsync(client, cancellationToken);
        var (tokens1, _) = await GetTokensAsync(client, cancellationToken);
        var challenges = ((challengesJson["result"] ?? challengesJson["Result"]) as JsonObject)!["challenges"] as JsonObject;
        await Assert.That(challenges).IsNotNull();

        List<(Guid InstanceId, JsonObject Record)> signInRecords = [];
        var dailyCount = 0;
        foreach (var (key, node) in challenges!)
        {
            if (node is not JsonObject record)
            {
                continue;
            }

            var duration = (record["duration"] ?? record["Duration"])?.GetValue<string>();
            if (string.Equals(duration, "SignIn", StringComparison.OrdinalIgnoreCase))
            {
                signInRecords.Add((Guid.Parse(key), record));
            }
            else if (string.Equals(duration, "PersonalTimed", StringComparison.OrdinalIgnoreCase))
            {
                dailyCount++;
            }
        }

        await Assert.That(signInRecords.Count).IsEqualTo(8);
        await Assert.That(dailyCount).IsEqualTo(3);

#pragma warning disable IDE0042 // Deconstruct variable declaration
        var root = signInRecords.Single(entry => (entry.Record["order"] ?? entry.Record["Order"])!.GetValue<int>() == 0);
        await Assert.That((root.Record["parentId"] ?? root.Record["ParentId"])?.GetValue<string>()).IsNull();

        var day1 = signInRecords.Single(entry => (entry.Record["order"] ?? entry.Record["Order"])!.GetValue<int>() == 1);
        await Assert.That((day1.Record["parentId"] ?? day1.Record["ParentId"])?.GetValue<string>()).IsEqualTo(root.InstanceId.ToString());
        await Assert.That((day1.Record["state"] ?? day1.Record["State"])?.GetValue<string>()).IsEqualTo("Completed");
        await Assert.That((day1.Record["isComplete"] ?? day1.Record["IsComplete"])?.GetValue<bool>()).IsTrue();

        var day2 = signInRecords.Single(entry => (entry.Record["order"] ?? entry.Record["Order"])!.GetValue<int>() == 2);
#pragma warning restore IDE0042 // Deconstruct variable declaration
        await Assert.That((day2.Record["state"] ?? day2.Record["State"])?.GetValue<string>()).IsEqualTo("Locked");

        var day1Token = tokens1.FirstOrDefault(token =>
            token.ClientType == "challenge.completed"
            && string.Equals(token.ClientProperties["challengeid"]?.GetValue<string>(), day1.InstanceId.ToString(), StringComparison.OrdinalIgnoreCase));
        await Assert.That(day1Token).IsNotNull();

        using (var redeemResp = await client.PostAsync($"/1/api/v1.1/player/tokens/{day1Token!.TokenId}/redeem", null, cancellationToken))
        {
            await Assert.That(redeemResp).IsOk();
        }

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var profile = await earthDb.Profiles.AsNoTracking().FirstAsync(profile => profile.Id == _fixture.ProfileId, cancellationToken);
            await Assert.That(profile.Rubies.Earned).IsEqualTo(initialRubies + expectedDay1Rubies);

            var crystalCount = await earthDb.StackableItems
                .AsNoTracking()
                .Where(item => item.ProfileId == _fixture.ProfileId && item.ItemId == CommonAdventureCrystalItemId)
                .Select(item => item.Count)
                .FirstAsync(cancellationToken);
            await Assert.That(crystalCount).IsEqualTo(3);

            var logEntry = await earthDb.ActivityLogs
                .OfType<ChallengeCompletedEntryEF>()
                .AsNoTracking()
                .FirstOrDefaultAsync(entry => entry.ProfileId == _fixture.ProfileId && entry.Duration == ChallengeDurationEF.SignIn && entry.Order == 1, cancellationToken);
            await Assert.That(logEntry).IsNotNull();
        }

        var (tokens2, _) = await GetTokensAsync(client, cancellationToken);
        var reissued = tokens2.Any(token =>
            token.ClientType == "challenge.completed"
            && string.Equals(token.ClientProperties["challengeid"]?.GetValue<string>(), day1.InstanceId.ToString(), StringComparison.OrdinalIgnoreCase));
        await Assert.That(reissued).IsFalse();
    }

    [Test, NotInParallel]
    public async Task DailyLogin_ConsecutiveDaysCycleWrapAndMissedDayReset(CancellationToken cancellationToken)
    {
        await ClearPlayerAssignmentStateAsync(_fixture.ProfileId, ChallengeDurationEF.SignIn, cancellationToken);

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        await GetChallengesJsonAsync(client, cancellationToken);

        Guid cycle1Id;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var state = await earthDb.PlayerDailyLoginStates.AsNoTracking().FirstAsync(dailyLoginState => dailyLoginState.ProfileId == _fixture.ProfileId, cancellationToken);
            await Assert.That(state.CurrentDay).IsEqualTo(1);
            cycle1Id = state.CurrentCycleId;
        }

        var yesterday = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime).AddDays(-1);
        for (var expectedDay = 2; expectedDay <= 7; expectedDay++)
        {
            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                await earthDb.PlayerDailyLoginStates
                    .Where(dailyLoginState => dailyLoginState.ProfileId == _fixture.ProfileId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(dailyLoginState => dailyLoginState.LastLoginDateUtc, yesterday), cancellationToken);
            }

            await GetChallengesJsonAsync(client, cancellationToken);
            var (tokens, _) = await GetTokensAsync(client, cancellationToken);

            await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
            {
                var state = await earthDb.PlayerDailyLoginStates.AsNoTracking().FirstAsync(dailyLoginState => dailyLoginState.ProfileId == _fixture.ProfileId, cancellationToken);
                await Assert.That(state.CurrentDay).IsEqualTo(expectedDay);
                await Assert.That(state.CurrentCycleId).IsEqualTo(cycle1Id);

                if (expectedDay == 7)
                {
                    var root = await earthDb.PlayerChallengeAssignments.AsNoTracking()
                        .FirstAsync(assignment => assignment.ProfileId == _fixture.ProfileId && assignment.InstanceId == state.RootInstanceId, cancellationToken);
                    await Assert.That(root.IsComplete).IsTrue();
                    await Assert.That(tokens.Any(token =>
                        token.ClientType == "challenge.completed"
                        && string.Equals(token.ClientProperties["challengeid"]?.GetValue<string>(), root.InstanceId.ToString(), StringComparison.OrdinalIgnoreCase))).IsTrue();
                }
            }
        }

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            await earthDb.PlayerDailyLoginStates
                .Where(dailyLoginState => dailyLoginState.ProfileId == _fixture.ProfileId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(dailyLoginState => dailyLoginState.LastLoginDateUtc, yesterday), cancellationToken);
        }

        await GetChallengesJsonAsync(client, cancellationToken);

        Guid cycle2Id;
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var state = await earthDb.PlayerDailyLoginStates.AsNoTracking().FirstAsync(dailyLoginState => dailyLoginState.ProfileId == _fixture.ProfileId, cancellationToken);
            await Assert.That(state.CurrentDay).IsEqualTo(1);
            await Assert.That(state.CurrentCycleId).IsNotEqualTo(cycle1Id);
            cycle2Id = state.CurrentCycleId;
        }

        var twoDaysAgo = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime).AddDays(-2);
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            await earthDb.PlayerDailyLoginStates
                .Where(dailyLoginState => dailyLoginState.ProfileId == _fixture.ProfileId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(dailyLoginState => dailyLoginState.CurrentDay, 3)
                    .SetProperty(dailyLoginState => dailyLoginState.LastLoginDateUtc, twoDaysAgo), cancellationToken);
        }

        await GetChallengesJsonAsync(client, cancellationToken);

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var state = await earthDb.PlayerDailyLoginStates.AsNoTracking().FirstAsync(dailyLoginState => dailyLoginState.ProfileId == _fixture.ProfileId, cancellationToken);
            await Assert.That(state.CurrentDay).IsEqualTo(1);
            await Assert.That(state.CurrentCycleId).IsNotEqualTo(cycle2Id);
        }
    }

    [Test, NotInParallel]
    public async Task DailyLogin_WebPortalEndpoints_GetPutAndValidation(CancellationToken cancellationToken)
    {
        using var webPortalClient = await CreateAuthenticatedWebPortalClientAsync(cancellationToken);

        var original = await webPortalClient.GetFromJsonAsync<DailyLoginConfigDto>("/api/challenges/daily-login", cancellationToken);
        await Assert.That(original).IsNotNull();
        await Assert.That(original!.Days.Count).IsEqualTo(7);

        // Validation: Day 7 with only 1 non-crystal reward -> 400 BadRequest
        var invalidDays = original.Days
            .Select(day => day.Day == 7
                ? day with { Rewards = new SeasonRewardsDto(Rubies: 10, ExperiencePoints: 0, Level: null, Items: [], Buildplates: [], PersonaItems: []) }
                : day)
            .ToList();

        using (var badResponse = await webPortalClient.PutAsJsonAsync("/api/challenges/daily-login", new SaveDailyLoginConfigCommand(original.RootTranslations, invalidDays), cancellationToken))
        {
            await Assert.That(badResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }

        try
        {
            var updatedDays = original.Days
                .Select(day => day.Day == 1
                    ? day with
                    {
                        IncludeDailyCrystal = !day.IncludeDailyCrystal,
                        Rewards = new SeasonRewardsDto(Rubies: 8, ExperiencePoints: 0, Level: null, Items: [], Buildplates: [], PersonaItems: []),
                    }
                    : day)
                .ToList();

            using var putResp = await webPortalClient.PutAsJsonAsync("/api/challenges/daily-login", new SaveDailyLoginConfigCommand(original.RootTranslations, updatedDays), cancellationToken);
            await Assert.That(putResp).IsOk();
            var saved = await putResp.Content.ReadFromJsonAsync<DailyLoginConfigDto>(cancellationToken);
            await Assert.That(saved).IsNotNull();
            var savedDay1 = saved!.Days.Single(day => day.Day == 1);
            await Assert.That(savedDay1.IncludeDailyCrystal).IsEqualTo(!original.Days.Single(day => day.Day == 1).IncludeDailyCrystal);
            await Assert.That(savedDay1.Rewards.Rubies).IsEqualTo(8);
        }
        finally
        {
            using var restoreResp = await webPortalClient.PutAsJsonAsync("/api/challenges/daily-login", new SaveDailyLoginConfigCommand(original.RootTranslations, original.Days), cancellationToken);
            await Assert.That(restoreResp).IsOk();
        }
    }
}
