using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Types.Inventory;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapGet("buildplates/shared/{sharedBuildplateId}")]
[MapGroup<ApiV1Group>]
internal sealed partial class GetSharedBuildplate(
    EarthDbContext earthDb,
    ObjectStoreClient objectStore,
    BuildplateInstancesManager buildplateInstancesManager,
    StaticDataProvider staticData,
    ILogger<GetSharedBuildplate> logger)
{
    internal readonly record struct Query(Guid SharedBuildplateId, HttpContext HttpContext);

    private async ValueTask<Results<Ok<EarthApiResponse<SharedBuildplate>>, BadRequest, NotFound, InternalServerError>> HandleAsync(
        [AsParameters] Query query,
        CancellationToken cancellationToken)
    {
        var sharedBuildplate = await earthDb.SharedBuildplates
            .AsNoTracking()
            .FirstOrDefaultAsync(sharedBuildplate => sharedBuildplate.Id == query.SharedBuildplateId, cancellationToken: cancellationToken);

        if (sharedBuildplate is null)
        {
            return TypedResults.NotFound();
        }

        var serverData = await objectStore.GetArrayAsync(sharedBuildplate.ServerDataObjectId, cancellationToken);
        if (serverData is null)
        {
            LogSharedBuildplateServerDataNotFound(logger, sharedBuildplate.ServerDataObjectId, query.SharedBuildplateId);
            return TypedResults.InternalServerError();
        }

        var preview = await buildplateInstancesManager.GetBuildplatePreviewAsync(serverData, sharedBuildplate.Night, cancellationToken);
        if (preview is null)
        {
            LogSharedBuildplatePreviewGenerateError(logger, query.SharedBuildplateId);
            return TypedResults.InternalServerError();
        }

        var ownerProfile = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == sharedBuildplate.ProfileId)
            .Select(profile => new { profile.Username, })
            .FirstOrDefaultAsync(cancellationToken);

        if (query.HttpContext.TryGetProfileId(out var viewerProfileId) && viewerProfileId != sharedBuildplate.ProfileId)
        {
            await ActivityLogUtils.AddEntryAsync(earthDb, ResultsEF.Builder.Null, sharedBuildplate.ProfileId, new SharedBuildplateViewedEntryEF(sharedBuildplate.ProfileId, query.HttpContext.GetTimestamp()), cancellationToken);
            await PlayerStatisticsUtils.IncrementAsync(earthDb, sharedBuildplate.ProfileId, sharedBuildplateViews: 1, cancellationToken: cancellationToken);
        }

        return TypedResults.Ok(new EarthApiResponse<SharedBuildplate>(new SharedBuildplate(
            ownerProfile?.Username ?? sharedBuildplate.ProfileId.ToString(),
            TimeFormatter.FormatTime(sharedBuildplate.Created),
            new SharedBuildplateData(
                new Dimension(sharedBuildplate.Size, sharedBuildplate.Size),
                new Offset(0, sharedBuildplate.Offset, 0),
                sharedBuildplate.BlocksPerMeter,
                SharedBuildplateDataType.SURVIVAL,
                SurfaceOrientation.HORIZONTAL,
                preview,
                0
            ),
            new InventoryResponse(
                [.. sharedBuildplate.Hotbar.Select(item => item is not null ? new HotbarItem(
                    item.Uuid,
                    item.Count,
                    item.InstanceId,
                    item.InstanceId is not null ? ItemWear.WearToHealth(item.Uuid, item.Wear, staticData.Catalog.ItemsCatalog) : 0.0f
                ) : null)],
                [.. sharedBuildplate.Hotbar
                    .Where(item => item is not null && item.InstanceId is null)
                    .Select(item => item!.Uuid)
                    .Distinct()
                    .Select(uuid => new StackableInventoryItem(
                        uuid,
                        0,
                        1,
                        new StackableInventoryItemTime(TimeFormatter.FormatTime(0)),
                        new StackableInventoryItemTime(TimeFormatter.FormatTime(0))
                    ))],
                [.. sharedBuildplate.Hotbar
                    .Where(item => item is not null && item.InstanceId is not null)
                    .Select(item => item!.Uuid)
                    .Distinct()
                    .Select(uuid => new NonStackableInventoryItem(
                        uuid,
                        [],
                        1,
                        new NonStackableInventoryItemTime(TimeFormatter.FormatTime(0)),
                        new NonStackableInventoryItemTime(TimeFormatter.FormatTime(0))
                    ))]
            )
        )));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Data object {ServerDataObjectId} for shared buildplate {BuildplateId} could not be loaded from object store")]
    private static partial void LogSharedBuildplateServerDataNotFound(ILogger logger, Guid ServerDataObjectId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not get preview for shared buildplate '{BuildplateId}'")]
    private static partial void LogSharedBuildplatePreviewGenerateError(ILogger logger, Guid BuildplateId);
}
