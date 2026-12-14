using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.AuthServer.Utils;
using Solace.Db.Earth;
using Solace.EventBus.Client;
using Solace.StaticData;
using Solace.WebPortal.Common;

namespace Solace.WebPortal.Features.Challenges.Data;

[Handler]
[MapPost("data/update")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.EditSeasonsAndChallenges)]
public static partial class UpdateData
{
    public sealed record Command;

    private static async ValueTask<Ok> HandleAsync(
        Command? _,
        EarthDbContext earthDb,
        EventBusClient eventBus,
        StaticDataProvider staticData,
        TimeProvider timeProvider,
        CancellationToken cancellationToken
    )
    {
        await DataSeedUtils.SeedChallengesDataAsync(earthDb, staticData.Challenges, staticData.Catalog, update: true, force: false, timeProvider, cancellationToken);

        await eventBus.PublishAsync("seasons", "seasons_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);
        return TypedResults.Ok();
    }
}
