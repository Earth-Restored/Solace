using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapPost("multiplayer/encounters/{encounterId}/instances")]
[MapGroup<ApiV1Group>]
internal static partial class CreateEncounterInstance
{
    internal readonly record struct Command(Guid EncounterId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<BuildplateInstance>>, NotFound, BadRequest, InternalServerError>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        BuildplateInstancesManager buildplateInstancesManager,
        TappablesManager tappablesManager,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var encounterInstanceRequest = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.EncounterInstanceRequest, cancellationToken);

        return encounterInstanceRequest is null
            ? TypedResults.BadRequest()
            : await BuildplatesHelpers.GetNewEncounterBuildplateInstanceResponseAsync(earthDb, buildplateInstancesManager, profileId, command.EncounterId, encounterInstanceRequest.TileId, tappablesManager, cancellationToken);
    }
}
