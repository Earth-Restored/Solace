using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapGet("multiplayer/partitions/{partitionId}/instances/{instanceId}")]
[MapGroup<ApiV1Group>]
internal static partial class GetInstanceStatus
{
    internal readonly record struct Query(Guid PartitionId, Guid InstanceId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<BuildplateInstance>>, BadRequest, NotFound>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        BuildplateInstancesManager buildplateInstancesManager,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var instanceInfo = buildplateInstancesManager.GetInstanceInfo(query.InstanceId);
        if (instanceInfo is null || instanceInfo.ShuttingDown)
        {
            return TypedResults.NotFound();
        }

        if (instanceInfo.Type is BuildplateInstancesManager.InstanceType.BUILD or BuildplateInstancesManager.InstanceType.PLAY)
        {
            var isMappedGuest = buildplateInstancesManager.GetInstanceIdForPlayer(profileId) == query.InstanceId;
            if (!isMappedGuest)
            {
                var buildplateExists = await earthDb.PlayerBuildplates
                    .AsNoTracking()
                    .AnyAsync(buildplate => buildplate.Id == instanceInfo.BuildplateId && buildplate.ProfileId == profileId, cancellationToken: cancellationToken);

                if (!buildplateExists)
                {
                    return TypedResults.NotFound();
                }
            }
        }
        else if (instanceInfo.Type is BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE)
        {
            var isOwnerOrMappedGuest = instanceInfo.PlayerId == profileId
                || buildplateInstancesManager.GetInstanceIdForPlayer(profileId) == query.InstanceId;
            if (!isOwnerOrMappedGuest)
            {
                return TypedResults.NotFound();
            }

            buildplateInstancesManager.MapPlayerToInstance(profileId, query.InstanceId);
        }
        else if (instanceInfo.Type is BuildplateInstancesManager.InstanceType.ENCOUNTER)
        {
            buildplateInstancesManager.MapPlayerToInstance(profileId, query.InstanceId);
        }

        var buildplateInstance = await BuildplatesHelpers.InstanceInfoToApiResponseAsync(earthDb, instanceInfo, cancellationToken);
        if (buildplateInstance is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(new EarthApiResponse<BuildplateInstance>(buildplateInstance));
    }
}
