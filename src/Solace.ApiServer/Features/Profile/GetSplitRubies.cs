using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Profile;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Profile;

[Handler]
[MapGet("player/splitRubies")]
[MapGroup<ApiV1Group>]
internal static partial class GetSplitRubies
{
    internal readonly record struct Query(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<SplitRubies>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        query.HttpContext.Response.Headers.CacheControl = "public,max-age=11200";

        var rubies = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => new { profile.Rubies.Purchased, profile.Rubies.Earned, })
            .FirstAsync(cancellationToken: cancellationToken);

        return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new(rubies.Purchased, rubies.Earned)));
    }
}
