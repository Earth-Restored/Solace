using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Global;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapPost("buildplates/{buildplateId}/share")]
[MapGroup<ApiV1Group>]
internal sealed partial class ShareBuildplate(
    EarthDbContext earthDb,
    ObjectStoreClient objectStore,
    ILogger<ShareBuildplate> logger)
{
    internal readonly record struct Command(Guid BuildplateId, HttpContext HttpContext);

    private async ValueTask<Results<Ok<EarthApiResponse<string>>, BadRequest, NotFound, InternalServerError>> HandleAsync(
        [AsParameters] Command command,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();

        var buildplate = await earthDb.PlayerBuildplates
            .AsNoTracking()
            .Where(buildplate => buildplate.Id == command.BuildplateId && buildplate.ProfileId == profileId)
            .Select(buildplate => new
            {
                buildplate.Size,
                buildplate.Offset,
                buildplate.BlocksPerMeter,
                buildplate.Night,
                buildplate.LastModified,
                buildplate.ServerDataObjectId,
                RequiredLevel = buildplate.Template != null ? buildplate.Template.RequiredLevel : null,
                CurrentProfileLevel = (int?)buildplate.Profile.Level
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (buildplate is null)
        {
            return TypedResults.NotFound();
        }

        if (buildplate.RequiredLevel is > 1)
        {
            if (buildplate.CurrentProfileLevel is null)
            {
                return TypedResults.NotFound();
            }

            if (buildplate.CurrentProfileLevel < buildplate.RequiredLevel.Value)
            {
                return TypedResults.BadRequest();
            }
        }

        var hotbar = await earthDb.Hotbars
            .AsNoTracking()
            .FirstAsync(hotbar => hotbar.Id == profileId, cancellationToken: cancellationToken);

        using var serverData = await objectStore.GetStreamAsync(buildplate.ServerDataObjectId, cancellationToken);
        if (serverData is null)
        {
            LogBuildplateServerDataNotFound(logger, buildplate.ServerDataObjectId, command.BuildplateId);
            return TypedResults.InternalServerError();
        }

        var sharedBuildplateServerDataObjectId = await objectStore.StoreAsync(serverData, cancellationToken);
        if (sharedBuildplateServerDataObjectId is null)
        {
            LogSharedBuildplateServerDataStoreError(logger, command.BuildplateId);
            return TypedResults.InternalServerError();
        }

        var sharedBuildplate = new SharedBuildplateEF()
        {
            ProfileId = profileId,
            Size = buildplate.Size,
            Offset = buildplate.Offset,
            BlocksPerMeter = buildplate.BlocksPerMeter,
            Night = buildplate.Night,
            Created = requestStartedOn,
            BuildplateLastModifed = buildplate.LastModified,
            ServerDataObjectId = sharedBuildplateServerDataObjectId.Value,
            LastViewed = requestStartedOn,
            NumberOfTimesViewed = 0,
        };

        for (var index = 0; index < 7; index++)
        {
            var item = hotbar.Items[index];
            SharedBuildplateEF.HotbarItem? sharedBuildplateHotbarItem;
            if (item is null)
            {
                sharedBuildplateHotbarItem = null;
            }
            else if (item.InstanceId is null)
            {
                sharedBuildplateHotbarItem = new SharedBuildplateEF.HotbarItem(item.Uuid, item.Count, null, 0);
            }
            else
            {
                var instance = await earthDb.NonStackableItems
                    .AsNoTracking()
                    .FirstOrDefaultAsync(instance => instance.ProfileId == profileId && instance.ItemId == item.Uuid && instance.InstanceId == item.InstanceId.Value, cancellationToken);
                sharedBuildplateHotbarItem = new SharedBuildplateEF.HotbarItem(item.Uuid, 1, item.InstanceId, instance?.Wear ?? 0);
            }

            sharedBuildplate.Hotbar[index] = sharedBuildplateHotbarItem;
        }

        try
        {
            earthDb.SharedBuildplates.Add(sharedBuildplate);
            await earthDb.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            LogSharedBuildplateDBStoreError(logger, exception, command.BuildplateId);
            await objectStore.DeleteAsync(sharedBuildplateServerDataObjectId.Value, cancellationToken);
            return TypedResults.InternalServerError();
        }

        await ActivityLogUtils.AddEntryAsync(earthDb, ResultsEF.Builder.Null, profileId, new BuildplateSharedEntryEF(profileId, requestStartedOn), cancellationToken);

        return TypedResults.Ok(new EarthApiResponse<string>($"minecraftearth://sharedbuildplate?id={sharedBuildplate.Id}"));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Data object {ServerDataObjectId} for buildplate {BuildplateId} could not be loaded from object store")]
    private static partial void LogBuildplateServerDataNotFound(ILogger logger, Guid ServerDataObjectId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not store data object for shared buildplate '{BuildplateId}' in object store")]
    private static partial void LogSharedBuildplateServerDataStoreError(ILogger logger, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to store shared buildplate '{BuildplateId}' to db")]
    private static partial void LogSharedBuildplateDBStoreError(ILogger logger, Exception exception, Guid BuildplateId);
}
