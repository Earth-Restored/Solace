using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapPost("multiplayer/join/instances")]
[MapGroup<ApiV1Group>]
internal static partial class JoinMultiplayerInstance
{
    internal readonly record struct Command(HttpContext HttpContext);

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

        var joinRequest = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.JoinMultiplayerInstanceRequest, cancellationToken);
        if (joinRequest is null || string.IsNullOrWhiteSpace(joinRequest.PlayerJoinCode))
        {
            return TypedResults.BadRequest();
        }

        var instanceInfo = buildplateInstancesManager.FindInstanceByJoinCode(joinRequest.PlayerJoinCode);
        if (instanceInfo is null)
        {
            return TypedResults.NotFound();
        }

        buildplateInstancesManager.MapPlayerToInstance(profileId, instanceInfo.InstanceId);

        var buildplateInstance = await BuildplatesHelpers.InstanceInfoToApiResponseAsync(earthDb, instanceInfo, cancellationToken);
        if (buildplateInstance is null)
        {
            return TypedResults.InternalServerError();
        }

        return TypedResults.Ok(new EarthApiResponse<BuildplateInstance>(buildplateInstance));
    }
}
