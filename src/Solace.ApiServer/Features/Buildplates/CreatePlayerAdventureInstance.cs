using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapPost("multiplayer/player/adventures/{adventureId}/instances")]
[MapGroup<ApiV1Group>]
internal static partial class CreatePlayerAdventureInstance
{
    internal readonly record struct Command(Guid AdventureId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<BuildplateInstance>>, NotFound, BadRequest, InternalServerError>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        BuildplateInstancesManager buildplateInstancesManager,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var now = command.HttpContext.GetTimestamp();
        var activeAdventure = await earthDb.PlayerActiveAdventures
            .AsNoTracking()
            .FirstOrDefaultAsync(activeAdventure => activeAdventure.Id == command.AdventureId && activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime > now, cancellationToken);

        if (activeAdventure is null)
        {
            return TypedResults.NotFound();
        }

        var encounterBuildplate = await earthDb.EncounterBuildplates
            .AsNoTracking()
            .Where(encounter => encounter.Id == activeAdventure.AdventureBuildplateId)
            .Select(encounter => new { encounter.Night })
            .FirstOrDefaultAsync(cancellationToken);

        if (encounterBuildplate is null)
        {
            return TypedResults.NotFound();
        }

        var instanceId = await buildplateInstancesManager.RequestBuildplateInstanceAsync(
            profileId,
            activeAdventure.Id,
            activeAdventure.AdventureBuildplateId,
            null,
            BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE,
            activeAdventure.ExpirationTime,
            encounterBuildplate.Night,
            cancellationToken
        );

        if (instanceId is null)
        {
            return TypedResults.InternalServerError();
        }

        buildplateInstancesManager.MapPlayerToInstance(profileId, instanceId.Value);

        var instanceInfo = buildplateInstancesManager.GetInstanceInfo(instanceId.Value);
        if (instanceInfo is null)
        {
            return TypedResults.InternalServerError();
        }

        var buildplateInstance = await BuildplatesHelpers.InstanceInfoToApiResponseAsync(earthDb, instanceInfo, cancellationToken);
        if (buildplateInstance is null)
        {
            return TypedResults.InternalServerError();
        }

        return TypedResults.Ok(new EarthApiResponse<BuildplateInstance>(buildplateInstance));
    }
}
