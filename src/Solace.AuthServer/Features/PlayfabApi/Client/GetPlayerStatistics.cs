using System.Diagnostics;
using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.PlayfabApi.Client;

[Handler]
[MapPost("Client/GetPlayerStatistics")]
[MapGroup<PlayfabApiGroup>]
public sealed partial class GetPlayerStatistics(
    CryptoSecrets cryptoSecrets,
    IDbContextFactory<EarthDbContext> earthDbFactory,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider,
    ILogger<GetPlayerStatistics> logger
)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Query(
        string[]? StatisticNames
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Response(
        IEnumerable<Statistic> Statistics
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Statistic(
        string StatisticName,
        long Value
    );

    private async ValueTask<Results<Ok<OkResponse<Response>>, ForbidHttpResult, BadRequest>> HandleAsync(
        Query query,
        CancellationToken cancellationToken
    )
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        if (!httpContext.Request.Headers.TryGetValue("X-Authorization", out var tokenHeader) || tokenHeader.Count < 1)
        {
            return TypedResults.BadRequest();
        }

        var tokenMatch = ClientUtils.GetAuthRegex().Match(tokenHeader[0] ?? "");

        var tokenString = tokenMatch.Success ? tokenMatch.Groups["token"].Value : null;

        if (tokenString is null)
        {
            return TypedResults.BadRequest();
        }

        var token = JwtUtils.Verify<PlayfabSessionTicket>(tokenString, cryptoSecrets.PlayfabSessionTicketSecret, logger, timeProvider);
        if (token is null)
        {
            return TypedResults.Forbid();
        }

        await using var earthDb = await earthDbFactory.CreateDbContextAsync(cancellationToken);

        var playerStatistics = await earthDb.PlayerStatistics
            .AsNoTracking()
            .FirstOrDefaultAsync(statistics => statistics.Id == token.Data.UserId, cancellationToken);

        var statistics = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["BlocksPlaced"] = playerStatistics?.BlocksPlaced ?? 0,
            ["BlocksCollected"] = playerStatistics?.BlocksCollected ?? 0,
            ["Deaths"] = playerStatistics?.Deaths ?? 0,
            ["ItemsCrafted"] = playerStatistics?.ItemsCrafted ?? 0,
            ["ItemsSmelted"] = playerStatistics?.ItemsSmelted ?? 0,
            ["ToolsBroken"] = playerStatistics?.ToolsBroken ?? 0,
            ["MobsKilled"] = playerStatistics?.MobsKilled ?? 0,
            ["BuildplateSeconds"] = playerStatistics?.BuildplateSeconds ?? 0,
            ["SharedBuildplateViews"] = playerStatistics?.SharedBuildplateViews ?? 0,
            ["AdventuresPlayed"] = playerStatistics?.AdventuresPlayed ?? 0,
            ["TappablesCollected"] = playerStatistics?.TappablesCollected ?? 0,
            ["MobsCollected"] = playerStatistics?.MobsCollected ?? 0,
            ["ChallengesCompleted"] = playerStatistics?.ChallengesCompleted ?? 0,
        };

        var resultStatistics = query.StatisticNames is { Length: > 0 }
            ? query.StatisticNames
                .Where(statistics.ContainsKey)
                .Select(field => new Statistic(field, statistics[field]))
            : statistics.Select(entry => new Statistic(entry.Key, entry.Value));

        return TypedResults.Ok(new OkResponse<Response>(
            200,
            "OK",
            new Response(resultStatistics)
        ));
    }
}