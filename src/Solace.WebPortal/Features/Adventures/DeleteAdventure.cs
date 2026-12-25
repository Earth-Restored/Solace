using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.WebPortal.Common;
using Solace.WebPortal.Data;

namespace Solace.WebPortal.Features.Adventures;

[Handler]
[MapDelete("{id}")]
[MapGroup<AdventuresGroup>]
[Authorize(Policy = Permissions.ManageBuildplates)]
public sealed partial class DeleteAdventure(
    EarthDbContext earthDb,
    ApplicationDbContext appDb,
    ObjectStoreClient objectStore
)
{
    public sealed record Command(Guid Id);

    private async ValueTask<Results<NoContent, NotFound>> HandleAsync(
        Command command,
        CancellationToken cancellationToken)
    {
        var adventure = await earthDb.EncounterBuildplates.FirstOrDefaultAsync(encounter => encounter.Id == command.Id, cancellationToken);
        if (adventure is null)
        {
            return TypedResults.NotFound();
        }

        var serverDataId = adventure.ServerDataObjectId;
        var previewId = adventure.PreviewObjectId;

        earthDb.EncounterBuildplates.Remove(adventure);
        await earthDb.SaveChangesAsync(cancellationToken);

        await objectStore.DeleteAsync(serverDataId, cancellationToken);
        if (previewId is not null)
        {
            await objectStore.DeleteAsync(previewId.Value, cancellationToken);
        }

        await appDb.BuildplatePreviews
            .Where(preview => preview.BuildplateId == command.Id && preview.PlayerId == Guid.Empty)
            .ExecuteDeleteAsync(cancellationToken);

        return TypedResults.NoContent();
    }
}
