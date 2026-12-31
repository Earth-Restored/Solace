using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace Solace.ApiServer.Features.Buildplates;

internal static class BuildplatesHelpers
{
    [JsonConverter(typeof(JsonStringEnumConverter<Source>))]
    private enum Source
    {
        PLAYER,
        SHARED,
        ENCOUNTER
    }

    private sealed record BuildplateGeometry(int Size, int Offset, int Scale, Buildplate.Model.AdventureRarity? Rarity = null);

    public static async Task<Results<Ok<EarthApiResponse<BuildplateInstance>>, InternalServerError, NotFound, BadRequest>> GetNewBuildplateInstanceResponseAsync(
        EarthDbContext earthDb,
        BuildplateInstancesManager buildplateInstancesManager,
        Guid profileId,
        Guid buildplateId,
        BuildplateInstancesManager.InstanceType type,
        CancellationToken cancellationToken)
    {
        var buildplate = await earthDb.PlayerBuildplates
            .AsNoTracking()
            .Where(buildplate => buildplate.Id == buildplateId && buildplate.ProfileId == profileId)
            .Select(buildplate => new { buildplate.Night, buildplate.TemplateId, })
            .FirstOrDefaultAsync(cancellationToken);

        if (buildplate is null)
        {
            return TypedResults.NotFound();
        }

        var instanceId = await buildplateInstancesManager.RequestBuildplateInstanceAsync(profileId, null, buildplateId, buildplate.TemplateId, type, DateTimeOffset.MinValue, buildplate.Night, cancellationToken);
        if (instanceId is null)
        {
            return TypedResults.InternalServerError();
        }

        var instanceInfo = buildplateInstancesManager.GetInstanceInfo(instanceId.Value);
        if (instanceInfo is null)
        {
            return TypedResults.InternalServerError();
        }

        var buildplateInstance = await InstanceInfoToApiResponseAsync(earthDb, instanceInfo, cancellationToken);
        if (buildplateInstance is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(new EarthApiResponse<BuildplateInstance>(buildplateInstance));
    }

    public static async Task<Results<Ok<EarthApiResponse<BuildplateInstance>>, NotFound, BadRequest, InternalServerError>> GetNewSharedBuildplateInstanceResponseAsync(
        EarthDbContext earthDb,
        BuildplateInstancesManager buildplateInstancesManager,
        Guid profileId,
        Guid sharedBuildplateId,
        BuildplateInstancesManager.InstanceType type,
        CancellationToken cancellationToken)
    {
        var sharedBuildplate = await earthDb.SharedBuildplates
            .AsNoTracking()
            .Where(sharedBuildplate => sharedBuildplate.Id == sharedBuildplateId)
            .Select(sharedBuildplate => new { sharedBuildplate.Night, })
            .FirstOrDefaultAsync(cancellationToken);

        if (sharedBuildplate is null)
        {
            return TypedResults.NotFound();
        }

        var instanceId = await buildplateInstancesManager.RequestBuildplateInstanceAsync(profileId, null, sharedBuildplateId, null, type, DateTimeOffset.MinValue, sharedBuildplate.Night, cancellationToken);
        if (instanceId is null)
        {
            return TypedResults.InternalServerError();
        }

        var instanceInfo = buildplateInstancesManager.GetInstanceInfo(instanceId.Value);
        if (instanceInfo is null)
        {
            return TypedResults.InternalServerError();
        }

        var buildplateInstance = await InstanceInfoToApiResponseAsync(earthDb, instanceInfo, cancellationToken);
        if (buildplateInstance is null)
        {
            return TypedResults.InternalServerError();
        }

        return TypedResults.Ok(new EarthApiResponse<BuildplateInstance>(buildplateInstance));
    }

    public static async Task<Results<Ok<EarthApiResponse<BuildplateInstance>>, NotFound, BadRequest, InternalServerError>> GetNewEncounterBuildplateInstanceResponseAsync(
        EarthDbContext earthDb,
        BuildplateInstancesManager buildplateInstancesManager,
        Guid profileId,
        Guid encounterId,
        string tileIdStr,
        DateTimeOffset requestTime,
        float? playerLatitude,
        float? playerLongitude,
        TappablesManager tappablesManager,
        StaticData.StaticDataProvider staticData,
        CancellationToken cancellationToken)
    {
        if (!TappablesManager.TryParseTileId(tileIdStr, out var tileId))
        {
            return TypedResults.BadRequest();
        }

        var encounter = tappablesManager.GetEncounterWithId(encounterId, tileId);
        if (encounter is null)
        {
            return TypedResults.NotFound();
        }

        var extraRadiusMeters = 0;
        if (playerLatitude.HasValue && playerLongitude.HasValue)
        {
            var boosts = await earthDb.Boosts
                .AsNoTracking()
                .FirstOrDefaultAsync(boosts => boosts.Id == profileId, cancellationToken);

            if (boosts is not null)
            {
                foreach (var effect in Common.Utils.BoostUtils.GetActiveEffects(boosts, requestTime, staticData.Catalog))
                {
                    if (effect.Type is StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.TAPPABLE_RADIUS)
                    {
                        extraRadiusMeters += effect.Value;
                    }
                }
            }
        }

        if (!TappablesManager.IsEncounterValidFor(encounter, requestTime, playerLatitude, playerLongitude, extraRadiusMeters))
        {
            return TypedResults.BadRequest();
        }

        var encounterBuildplate = await earthDb.EncounterBuildplates
            .AsNoTracking()
            .Where(dbEncounter => dbEncounter.Id == encounter.EncounterBuildplateId)
            .Select(dbEncounter => new { dbEncounter.Night })
            .FirstOrDefaultAsync(cancellationToken);

        var instanceId = await buildplateInstancesManager.RequestBuildplateInstanceAsync(
            null,
            encounterId,
            encounter.EncounterBuildplateId,
            null,
            BuildplateInstancesManager.InstanceType.ENCOUNTER,
            encounter.SpawnTime + encounter.ValidFor,
            encounterBuildplate?.Night ?? false,
            cancellationToken
        );

        if (instanceId is null)
        {
            return TypedResults.InternalServerError();
        }

        buildplateInstancesManager.MapPlayerToInstance(profileId, instanceId.Value);
        buildplateInstancesManager.MarkEncounterDirty(encounterId);

        var instanceInfo = buildplateInstancesManager.GetInstanceInfo(instanceId.Value);
        if (instanceInfo is null)
        {
            return TypedResults.InternalServerError();
        }

        var buildplateInstance = await InstanceInfoToApiResponseAsync(earthDb, instanceInfo, cancellationToken);
        if (buildplateInstance is null)
        {
            return TypedResults.InternalServerError();
        }

        return TypedResults.Ok(new EarthApiResponse<BuildplateInstance>(buildplateInstance));
    }

    public static async Task<BuildplateInstance?> InstanceInfoToApiResponseAsync(
        EarthDbContext earthDb,
        BuildplateInstancesManager.InstanceInfo instanceInfo,
        CancellationToken cancellationToken)
    {
        var (fullsize, gameplayMode, source) = instanceInfo.Type switch
        {
            BuildplateInstancesManager.InstanceType.BUILD => (false, BuildplateInstance.GameplayMetadataR.GameplayModeE.BUILDPLATE, Source.PLAYER),
            BuildplateInstancesManager.InstanceType.PLAY => (true, BuildplateInstance.GameplayMetadataR.GameplayModeE.BUILDPLATE_PLAY, Source.PLAYER),
            BuildplateInstancesManager.InstanceType.SHARED_BUILD => (true, BuildplateInstance.GameplayMetadataR.GameplayModeE.SHARED_BUILDPLATE_PLAY, Source.SHARED),
            BuildplateInstancesManager.InstanceType.SHARED_PLAY => (true, BuildplateInstance.GameplayMetadataR.GameplayModeE.SHARED_BUILDPLATE_PLAY, Source.SHARED),
            BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE => (true, BuildplateInstance.GameplayMetadataR.GameplayModeE.ENCOUNTER, Source.ENCOUNTER),
            _ => throw new UnreachableException(),
        };

        int size;
        int offset;
        int scale;
        Rarity? rarity = null;
        switch (source)
        {
            case Source.PLAYER:
                {
                    Debug.Assert(instanceInfo.PlayerId is not null);

                    var buildplate = await earthDb.PlayerBuildplates
                        .AsNoTracking()
                        .Where(buildplate => buildplate.Id == instanceInfo.BuildplateId && buildplate.ProfileId == instanceInfo.PlayerId)
                        .Select(buildplate => new { buildplate.Size, buildplate.Offset, buildplate.BlocksPerMeter, })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (buildplate is null)
                    {
                        return null;
                    }

                    size = buildplate.Size;
                    offset = buildplate.Offset;
                    scale = buildplate.BlocksPerMeter;
                }

                break;
            case Source.SHARED:
                {
                    var sharedBuildplate = await earthDb.SharedBuildplates
                        .AsNoTracking()
                        .Where(sharedBuildplate => sharedBuildplate.Id == instanceInfo.BuildplateId)
                        .Select(sharedBuildplate => new { sharedBuildplate.Size, sharedBuildplate.Offset, sharedBuildplate.BlocksPerMeter, })
                        .FirstOrDefaultAsync(cancellationToken);

                    if (sharedBuildplate is null)
                    {
                        return null;
                    }

                    size = sharedBuildplate.Size;
                    offset = sharedBuildplate.Offset;
                    scale = sharedBuildplate.BlocksPerMeter;
                }

                break;
            case Source.ENCOUNTER:
                {
                    var geometry = await GetEncounterBuildplateGeometryAsync(earthDb, instanceInfo.BuildplateId, cancellationToken);
                    if (geometry is null)
                    {
                        return null;
                    }

                    size = geometry.Size;
                    offset = geometry.Offset;
                    scale = geometry.Scale;
                    rarity = geometry.Rarity is { } geometryRarity ? Rarity.FromAdventure(geometryRarity) : null;
                }

                break;
            default:
                throw new UnreachableException();
        }

        return new BuildplateInstance(
            instanceInfo.InstanceId,
            instanceInfo.BuildplateId,
            "d.projectearth.dev",
            instanceInfo.Address,
            instanceInfo.Port,
            instanceInfo.Ready,
            instanceInfo.Ready ? BuildplateInstance.ApplicationStatusE.READY : BuildplateInstance.ApplicationStatusE.UNKNOWN,
            instanceInfo.Ready ? BuildplateInstance.ServerStatusE.RUNNING : BuildplateInstance.ServerStatusE.QUEUED,
            Common.Json.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "buildplateid", instanceInfo.BuildplateId }
            }),
            "776932eeeb69",
            new BuildplateInstance.GameplayMetadataR(
                instanceInfo.BuildplateId,
                instanceInfo.TemplateId ?? Guid.Empty,
                instanceInfo.PlayerId,
                "2020.1217.02",
                instanceInfo.PlayerJoinCode ?? "CK06Yzm2",
                new Dimension(size, size),
                new Offset(0, offset, 0),
                !fullsize ? scale : 1,
                fullsize,
                gameplayMode,
                SurfaceOrientation.HORIZONTAL,
                null,
                rarity,
                [with(StringComparer.Ordinal)]
            ),
            new Coordinate(0.0f, 0.0f)
        );
    }

    private static async Task<BuildplateGeometry?> GetEncounterBuildplateGeometryAsync(
        EarthDbContext earthDb,
        Guid buildplateId,
        CancellationToken cancellationToken)
    {
        var encounterBuildplate = await earthDb.EncounterBuildplates
            .AsNoTracking()
            .FirstOrDefaultAsync(encounterBuildplate => encounterBuildplate.Id == buildplateId, cancellationToken);
        if (encounterBuildplate is not null)
        {
            return new BuildplateGeometry(encounterBuildplate.Size, encounterBuildplate.Offset, encounterBuildplate.BlocksPerMeter, encounterBuildplate.Rarity);
        }

        var templateBuildplate = await earthDb.TemplateBuildplates
            .AsNoTracking()
            .FirstOrDefaultAsync(templateBuildplate => templateBuildplate.Id == buildplateId, cancellationToken);
        return templateBuildplate is null
            ? null
            : new BuildplateGeometry(templateBuildplate.Size, templateBuildplate.Offset, templateBuildplate.BlocksPerMeter);
    }
}
