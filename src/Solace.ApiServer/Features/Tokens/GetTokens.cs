using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Services;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Tokens;

[Handler]
[MapGet("player/tokens")]
[MapGroup<ApiV1Group>]
internal static partial class GetTokens
{
    internal readonly record struct Query(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<TokensResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        SeasonService seasonService,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var results = new ResultsEF.Builder();
        var tutorialSeeded = await TutorialTokenSeeder.EnsureTutorialSeededAsync(earthDb, accountId, cancellationToken);
        if (tutorialSeeded)
        {
            results.Tokens();
            results.Challenges();
        }

        var (_, tokensChanged) = await seasonService.EnsureSeasonStartTokensAsync(earthDb, accountId, results, cancellationToken);
        if (tokensChanged)
        {
            results.Challenges();
        }

        var dailyOrSignInChanged = await challengeService.EnsureDailyAndSignInChallengesAsync(earthDb, accountId, results, includeSignIn: false, cancellationToken: cancellationToken);
        var hasUpdates = tutorialSeeded || tokensChanged || dailyOrSignInChanged;

        var tokens = earthDb.Tokens
            .AsNoTracking()
            .Where(token => token.ProfileId == accountId)
            .AsAsyncEnumerable();

        var tokensDictionary = await tokens
            .Select(token => new KeyValuePair<Guid, Token>(token.TokenId, TokenHelpers.TokenToApiResponse(token)))
            .ToDictionaryAsync(cancellationToken: cancellationToken);

        if (hasUpdates)
        {
            var updates = new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken));
            return TypedResults.Ok(new EarthApiResponse<TokensResponse>(new(tokensDictionary), updates));
        }

        return TypedResults.Ok(new EarthApiResponse<TokensResponse>(new(tokensDictionary)));
    }
}
