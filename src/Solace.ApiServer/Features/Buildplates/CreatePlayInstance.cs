using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapPost("multiplayer/buildplate/{buildplateId}/play/instances")]
[MapGroup<ApiV1Group>]
internal static partial class CreatePlayInstance
{
    internal readonly record struct Command(Guid BuildplateId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<BuildplateInstance>>, InternalServerError, NotFound, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        BuildplateInstancesManager buildplateInstancesManager,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var buildplateInfo = await earthDb.PlayerBuildplates
            .AsNoTracking()
            .Where(buildplate => buildplate.ProfileId == profileId && buildplate.Id == command.BuildplateId)
            .Select(buildplate => new
            {
                RequiredLevel = buildplate.Template != null ? buildplate.Template.RequiredLevel : null,
                CurrentProfileLevel = (int?)buildplate.Profile.Level
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (buildplateInfo is null)
        {
            return TypedResults.NotFound();
        }

        if (buildplateInfo.RequiredLevel is > 1)
        {
            if (buildplateInfo.CurrentProfileLevel is null)
            {
                return TypedResults.NotFound();
            }

            if (buildplateInfo.CurrentProfileLevel < buildplateInfo.RequiredLevel.Value)
            {
                return TypedResults.BadRequest();
            }
        }

        return await BuildplatesHelpers.GetNewBuildplateInstanceResponseAsync(earthDb, buildplateInstancesManager, profileId, command.BuildplateId, BuildplateInstancesManager.InstanceType.PLAY, cancellationToken);
    }
}
