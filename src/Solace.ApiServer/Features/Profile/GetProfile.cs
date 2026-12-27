using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Profile;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Profile;

[Handler]
[MapGet("player/profile/{userId}")]
[MapGroup<ApiV1Group>]
internal static partial class GetProfile
{
    internal readonly record struct Query(string UserId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<ProfileResponse>>, BadRequest, ForbidHttpResult, NotFound>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(query.UserId, out var accountId))
        {
            return TypedResults.BadRequest();
        }

        if (!query.HttpContext.TryGetProfileId(out var callerAccountId) || callerAccountId != accountId)
        {
            return TypedResults.Forbid();
        }

        var requestStartedOn = query.HttpContext.GetTimestamp();

        var profile = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => new { profile.Level, profile.Experience, profile.Health })
            .FirstOrDefaultAsync(cancellationToken: cancellationToken);

        if (profile is null)
        {
            return TypedResults.NotFound();
        }

        var boosts = await earthDb.Boosts
            .AsNoTracking()
            .FirstOrDefaultAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        if (boosts is null)
        {
            return TypedResults.NotFound();
        }

        var levels = staticData.Levels.Levels;
        var currentLevelExperience = profile.Experience - (profile.Level > 1 ? profile.Level - 2 < levels.Length ? levels[profile.Level - 2].ExperienceRequired : levels[^1].ExperienceRequired : 0);
        var experienceRemaining = profile.Level - 1 < levels.Length ? levels[profile.Level - 1].ExperienceRequired - profile.Experience : 0;

        var maxPlayerHealth = Common.Utils.BoostUtils.GetMaxPlayerHealth(boosts, requestStartedOn, staticData.Catalog);
        if (profile.Health > maxPlayerHealth)
        {
            await earthDb.Profiles
                .Where(profile => profile.Id == accountId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, maxPlayerHealth), cancellationToken);
        }

        return TypedResults.Ok(new EarthApiResponse<ProfileResponse>(new(
            Enumerable.Range(0, levels.Length).Select(levelIndex =>
            {
                var level = levels[levelIndex];
                return new KeyValuePair<int, ProfileResponse.LevelR>(levelIndex + 1, new(level.ExperienceRequired, LevelUtils.MakeLevelRewards(level).ToApiResponse()));
            }).ToDictionary(),
            profile.Experience,
            profile.Level,
            currentLevelExperience,
            experienceRemaining,
            profile.Health,
            profile.Health / (float)maxPlayerHealth * 100.0f
        )));
    }
}
