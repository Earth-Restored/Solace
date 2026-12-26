using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapPost("multiplayer/buildplate/shared/{sharedBuildplateId}/play/instances")]
[MapGroup<ApiV1Group>]
internal static partial class CreateSharedBuildplateInstance
{
    internal readonly record struct Command(Guid SharedBuildplateId, HttpContext HttpContext);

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

        var sharedBuildplateInstanceRequest = (await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.SharedBuildplateInstanceRequest, cancellationToken))!;

        return await BuildplatesHelpers.GetNewSharedBuildplateInstanceResponseAsync(
            earthDb,
            buildplateInstancesManager,
            profileId,
            command.SharedBuildplateId,
            sharedBuildplateInstanceRequest.FullSize ? BuildplateInstancesManager.InstanceType.SHARED_PLAY : BuildplateInstancesManager.InstanceType.SHARED_BUILD,
            cancellationToken);
    }
}
