using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Solace.ApiServer.Services;
using Solace.Buildplate.Connector.Model;
using Solace.Buildplate.Model;
using Solace.Common;
using Solace.Common.Asp.Auth;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Solace.StaticData;
using CICIBIEType = Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Solace.ApiServer.Utils;

internal sealed partial class BuildplateInstanceRequestHandler : IAsyncDisposable
{
    private readonly IDbContextFactory<EarthDbContext> _earthDbFactory;
    private readonly ObjectStoreClient _objectStoreClient;
    private readonly StaticDataProvider _staticData;
    private readonly Catalog _catalog;
    private readonly BuildplateInstancesManager _buildplateInstancesManager;
    private readonly AdventureSessionTracker _adventureSessionTracker;
    private readonly ChallengeService _challengeService;
    private readonly CryptoSecrets _cryptoSecrets;
    private readonly bool _keepInventoryOnAdventureDeath;
    private readonly IHostApplicationLifetime _lifetime;

    private readonly ILogger<BuildplateInstanceRequestHandler> _logger;
    private readonly ConcurrentDictionary<(Guid InstanceId, Guid PlayerId), DateTimeOffset> _sessionStartTimes = [];
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _buildplateSaveLocks = [];

    private RequestHandler? _requestHandler;

    public BuildplateInstanceRequestHandler(IDbContextFactory<EarthDbContext> earthDbFactory, ObjectStoreClient objectStoreClient, StaticDataProvider staticData, BuildplateInstancesManager buildplateInstancesManager, AdventureSessionTracker adventureSessionTracker, ChallengeService challengeService, CryptoSecrets cryptoSecrets, IConfiguration configuration, IHostApplicationLifetime lifetime, ILogger<BuildplateInstanceRequestHandler> logger)
    {
        _earthDbFactory = earthDbFactory;
        _objectStoreClient = objectStoreClient;
        _staticData = staticData;
        _catalog = staticData.Catalog;
        _buildplateInstancesManager = buildplateInstancesManager;
        _adventureSessionTracker = adventureSessionTracker;
        _challengeService = challengeService;
        _cryptoSecrets = cryptoSecrets;
        _keepInventoryOnAdventureDeath = configuration.GetValue<bool>("KeepInventoryOnAdventureDeath", false);
        _lifetime = lifetime;
        _logger = logger;

        _buildplateInstancesManager.InstanceStopped += OnInstanceStopped;
    }

    internal async Task InitializeAsync(EventBusClient eventBusClient)
        => _requestHandler = await eventBusClient.AddRequestHandlerAsync("buildplates",
            async (request, cancellationToken) =>
            {
                try
                {
                    var requestData = (string)request.Data.Value!;
                    LogHandlingBuildplatesRequest(request.Type);

                    switch (request.Type)
                    {
                        case "load":
                            {
                                var buildplateLoadRequest = ReadRawRequest<BuildplateLoadRequest>(requestData, _logger);
                                if (buildplateLoadRequest is null)
                                {
                                    return null;
                                }

                                var buildplateLoadResponse = await HandleLoadAsync(buildplateLoadRequest.PlayerId, buildplateLoadRequest.BuildplateId, cancellationToken);
                                return buildplateLoadResponse is not null ? Json.Serialize(buildplateLoadResponse) : (MessagePayload?)null;
                            }
                        case "loadShared":
                            {
                                var sharedBuildplateLoadRequest = ReadRawRequest<SharedBuildplateLoadRequest>(requestData, _logger);
                                if (sharedBuildplateLoadRequest is null)
                                {
                                    return null;
                                }

                                var buildplateLoadResponse = await HandleLoadSharedAsync(sharedBuildplateLoadRequest.SharedBuildplateId, cancellationToken);
                                return buildplateLoadResponse is not null ? Json.Serialize(buildplateLoadResponse) : (MessagePayload?)null;
                            }
                        case "loadEncounter":

                            {
                                var encounterBuildplateLoadRequest = ReadRawRequest<EncounterBuildplateLoadRequest>(requestData, _logger);
                                if (encounterBuildplateLoadRequest is null)
                                {
                                    return null;
                                }

                                var buildplateLoadResponse = await HandleLoadEncounterAsync(encounterBuildplateLoadRequest.EncounterBuildplateId, cancellationToken);
                                return buildplateLoadResponse is not null ? Json.Serialize(buildplateLoadResponse) : (MessagePayload?)null;
                            }
                        case "saved":
                            {
                                var requestWithInstanceId = ReadRequest<WorldSavedMessage>(requestData);
                                return requestWithInstanceId is null
                                    ? null
                                    : await HandleSavedAsync(requestWithInstanceId.InstanceId, requestWithInstanceId.Request.DataBase64, request.Timestamp, cancellationToken) ? "" : (MessagePayload?)null;
                            }
                        case "playerConnected":
                            {
                                LogHandlingPlayerConnectedRawPayload(requestData);
                                Guid instanceId;
                                PlayerConnectedRequest? playerConnectedRequest;
                                var requestWithInstanceId = ReadRequest<PlayerConnectedRequest>(requestData);
                                if (requestWithInstanceId is not null)
                                {
                                    instanceId = requestWithInstanceId.InstanceId;
                                    playerConnectedRequest = requestWithInstanceId.Request;
                                    LogPlayerConnectedExplicitInstanceId(instanceId);
                                }
                                else
                                {
                                    playerConnectedRequest = ReadRawRequest<PlayerConnectedRequest>(requestData, _logger);
                                    if (playerConnectedRequest is null)
                                    {
                                        LogFailedToParsePlayerConnectedRequest(requestData);
                                        return null;
                                    }

                                    var resolvedInstanceId = _buildplateInstancesManager.GetInstanceIdForPlayer(playerConnectedRequest.Uuid);
                                    if (resolvedInstanceId is null)
                                    {
                                        LogCouldNotResolveInstanceIdForPlayer(playerConnectedRequest.Uuid);
                                        return null;
                                    }

                                    instanceId = resolvedInstanceId.Value;
                                    LogResolvedInstanceIdForPlayer(instanceId, playerConnectedRequest.Uuid);
                                }

                                var playerConnectedResponse = await HandlePlayerConnectedAsync(instanceId, playerConnectedRequest, request.Timestamp, cancellationToken);
                                if (playerConnectedResponse is null)
                                {
                                    LogHandlePlayerConnectedReturnedNull(instanceId, playerConnectedRequest?.Uuid);
                                    return null;
                                }

                                return Json.Serialize(playerConnectedResponse);
                            }
                        case "playerDisconnected":
                            {
                                Guid instanceId;
                                PlayerDisconnectedRequest? playerDisconnectedRequest;
                                var requestWithInstanceId = ReadRequest<PlayerDisconnectedRequest>(requestData);
                                if (requestWithInstanceId is not null)
                                {
                                    instanceId = requestWithInstanceId.InstanceId;
                                    playerDisconnectedRequest = requestWithInstanceId.Request;
                                }
                                else
                                {
                                    playerDisconnectedRequest = ReadRawRequest<PlayerDisconnectedRequest>(requestData, _logger);
                                    if (playerDisconnectedRequest is null)
                                    {
                                        return null;
                                    }

                                    var resolved = _buildplateInstancesManager.GetInstanceIdForPlayer(playerDisconnectedRequest.PlayerId);
                                    if (resolved is null)
                                    {
                                        return null;
                                    }

                                    instanceId = resolved.Value;
                                }

                                var playerDisconnectedResponse = await HandlePlayerDisconnectedAsync(instanceId, playerDisconnectedRequest, request.Timestamp, cancellationToken);
                                return playerDisconnectedResponse is not null ? Json.Serialize(playerDisconnectedResponse) : (MessagePayload?)null;
                            }
                        case "playerDead":
                            {
                                Guid instanceId;
                                Guid playerId;
                                var requestWithInstanceId = ReadRequest<Guid>(requestData);
                                if (requestWithInstanceId is not null)
                                {
                                    instanceId = requestWithInstanceId.InstanceId;
                                    playerId = requestWithInstanceId.Request;
                                }
                                else
                                {
                                    var rawPlayerId = ReadRawRequest<string>(requestData, _logger);
                                    if (rawPlayerId is null || !Guid.TryParse(rawPlayerId, out playerId))
                                    {
                                        return null;
                                    }

                                    var resolved = _buildplateInstancesManager.GetInstanceIdForPlayer(playerId);
                                    if (resolved is null)
                                    {
                                        return null;
                                    }

                                    instanceId = resolved.Value;
                                }

                                var respawn = await HandlePlayerDeadAsync(instanceId, playerId, request.Timestamp, cancellationToken);
                                return respawn is not null ? Json.Serialize(respawn.Value) : (MessagePayload?)null;
                            }
                        case "getInitialPlayerState":
                            {
                                Guid instanceId;
                                Guid playerId;
                                var requestWithInstanceId = ReadRequest<Guid>(requestData);
                                if (requestWithInstanceId is not null)
                                {
                                    instanceId = requestWithInstanceId.InstanceId;
                                    playerId = requestWithInstanceId.Request;
                                }
                                else
                                {
                                    var rawPlayerId = ReadRawRequest<string>(requestData, _logger);
                                    if (rawPlayerId is null || !Guid.TryParse(rawPlayerId, out playerId))
                                    {
                                        return null;
                                    }

                                    var resolved = _buildplateInstancesManager.GetInstanceIdForPlayer(playerId);
                                    if (resolved is null)
                                    {
                                        return null;
                                    }

                                    instanceId = resolved.Value;
                                }

                                var initialPlayerStateResponse = await HandleGetInitialPlayerStateAsync(instanceId, playerId, request.Timestamp, cancellationToken);
                                return initialPlayerStateResponse is not null ? Json.Serialize(initialPlayerStateResponse) : (MessagePayload?)null;
                            }
                        case "getInventory":
                            {
                                Guid instanceId;
                                Guid playerId;
                                var requestWithInstanceId = ReadRequest<Guid>(requestData);
                                if (requestWithInstanceId is not null)
                                {
                                    instanceId = requestWithInstanceId.InstanceId;
                                    playerId = requestWithInstanceId.Request;
                                }
                                else
                                {
                                    var rawPlayerId = ReadRawRequest<string>(requestData, _logger);
                                    if (rawPlayerId is null || !Guid.TryParse(rawPlayerId, out playerId))
                                    {
                                        return null;
                                    }

                                    var resolved = _buildplateInstancesManager.GetInstanceIdForPlayer(playerId);
                                    if (resolved is null)
                                    {
                                        return null;
                                    }

                                    instanceId = resolved.Value;
                                }

                                var inventoryResponse = await HandleGetInventoryAsync(instanceId, playerId, cancellationToken);
                                return inventoryResponse is not null ? Json.Serialize(inventoryResponse) : (MessagePayload?)null;
                            }
                        case "inventoryAdd":
                            {
                                Guid instanceId;
                                InventoryAddItemMessage? inventoryAddItemMessage;
                                var requestWithInstanceId = ReadRequest<InventoryAddItemMessage>(requestData);
                                if (requestWithInstanceId is not null)
                                {
                                    instanceId = requestWithInstanceId.InstanceId;
                                    inventoryAddItemMessage = requestWithInstanceId.Request;
                                }
                                else
                                {
                                    inventoryAddItemMessage = ReadRawRequest<InventoryAddItemMessage>(requestData, _logger);
                                    if (inventoryAddItemMessage is null)
                                    {
                                        return null;
                                    }

                                    var resolved = _buildplateInstancesManager.GetInstanceIdForPlayer(inventoryAddItemMessage.PlayerId);
                                    if (resolved is null)
                                    {
                                        return null;
                                    }

                                    instanceId = resolved.Value;
                                }

                                return await HandleInventoryAddAsync(instanceId, inventoryAddItemMessage, request.Timestamp, cancellationToken) ? "" : (MessagePayload?)null;
                            }
                        case "inventoryRemove":
                            {
                                Guid instanceId;
                                InventoryRemoveItemRequest? inventoryRemoveItemRequest;
                                var requestWithBuildplateId = ReadRequest<InventoryRemoveItemRequest>(requestData);
                                if (requestWithBuildplateId is not null)
                                {
                                    instanceId = requestWithBuildplateId.InstanceId;
                                    inventoryRemoveItemRequest = requestWithBuildplateId.Request;
                                }
                                else
                                {
                                    inventoryRemoveItemRequest = ReadRawRequest<InventoryRemoveItemRequest>(requestData, _logger);
                                    if (inventoryRemoveItemRequest is null)
                                    {
                                        return null;
                                    }

                                    var resolved = _buildplateInstancesManager.GetInstanceIdForPlayer(inventoryRemoveItemRequest.PlayerId);
                                    if (resolved is null)
                                    {
                                        return null;
                                    }

                                    instanceId = resolved.Value;
                                }

                                var response = await HandleInventoryRemoveAsync(instanceId, inventoryRemoveItemRequest, cancellationToken);
                                return response is not null ? Json.Serialize(response) : (MessagePayload?)null;
                            }
                        case "inventoryUpdateWear":
                            {
                                Guid instanceId;
                                InventoryUpdateItemWearMessage? inventoryUpdateItemWearMessage;
                                var requestWithInstanceId = ReadRequest<InventoryUpdateItemWearMessage>(requestData);
                                if (requestWithInstanceId is not null)
                                {
                                    instanceId = requestWithInstanceId.InstanceId;
                                    inventoryUpdateItemWearMessage = requestWithInstanceId.Request;
                                }
                                else
                                {
                                    inventoryUpdateItemWearMessage = ReadRawRequest<InventoryUpdateItemWearMessage>(requestData, _logger);
                                    if (inventoryUpdateItemWearMessage is null)
                                    {
                                        return null;
                                    }

                                    var resolved = _buildplateInstancesManager.GetInstanceIdForPlayer(inventoryUpdateItemWearMessage.PlayerId);
                                    if (resolved is null)
                                    {
                                        return null;
                                    }

                                    instanceId = resolved.Value;
                                }

                                return await HandleInventoryUpdateWearAsync(instanceId, inventoryUpdateItemWearMessage, cancellationToken) ? "" : (MessagePayload?)null;
                            }
                        case "inventorySetHotbar":
                            {
                                Guid instanceId;
                                InventorySetHotbarMessage? inventorySetHotbarMessage;
                                var requestWithInstanceId = ReadRequest<InventorySetHotbarMessage>(requestData);
                                if (requestWithInstanceId is not null)
                                {
                                    instanceId = requestWithInstanceId.InstanceId;
                                    inventorySetHotbarMessage = requestWithInstanceId.Request;
                                }
                                else
                                {
                                    inventorySetHotbarMessage = ReadRawRequest<InventorySetHotbarMessage>(requestData, _logger);
                                    if (inventorySetHotbarMessage is null)
                                    {
                                        return null;
                                    }

                                    var resolved = _buildplateInstancesManager.GetInstanceIdForPlayer(inventorySetHotbarMessage.PlayerId);
                                    if (resolved is null)
                                    {
                                        return null;
                                    }

                                    instanceId = resolved.Value;
                                }

                                return await HandleInventorySetHotbarAsync(instanceId, inventorySetHotbarMessage, cancellationToken) ? "" : (MessagePayload?)null;
                            }
                        case "adventureChestOpened":
                            {
                                var chestRequest = ReadRawRequest<AdventureChestOpenedRequest>(requestData, _logger);
                                if (chestRequest is null)
                                {
                                    return null;
                                }

                                var chestResponse = await HandleAdventureChestOpenedAsync(chestRequest, request.Timestamp, cancellationToken);
                                return chestResponse is not null ? Json.Serialize(chestResponse) : (MessagePayload?)null;
                            }
                        case "adventureMobKilled":
                            {
                                var mobKilledRequest = ReadRawRequest<AdventureMobKilledRequest>(requestData, _logger);
                                if (mobKilledRequest is null)
                                {
                                    return null;
                                }

                                HandleAdventureMobKilled(mobKilledRequest);
                                return "";
                            }
                        case "playerSessionStats":
                            {
                                var sessionStatsRequest = ReadRawRequest<PlayerSessionStatsRequest>(requestData, _logger);
                                if (sessionStatsRequest is null)
                                {
                                    return null;
                                }

                                await HandlePlayerSessionStatsAsync(sessionStatsRequest, cancellationToken);
                                return "";
                            }
                        case "getAuthPublicKey":
                            return _cryptoSecrets.ExportBedrockAuthPublicKeyBase64();
                        case "findPlayerInstance":
                            {
                                var findPlayerRequest = ReadRawRequest<FindPlayerIdRequest>(requestData, _logger);
                                if (findPlayerRequest is null || !Guid.TryParse(findPlayerRequest.MinecraftName, out var playerId))
                                {
                                    return null;
                                }

                                var instanceInfo = _buildplateInstancesManager.GetInstanceInfoForPlayer(playerId);
                                if (instanceInfo is null)
                                {
                                    return null;
                                }

                                var inventoryType = instanceInfo.Type switch
                                {
                                    BuildplateInstancesManager.InstanceType.BUILD => InventoryType.SYNCED,
                                    BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE => InventoryType.BACKPACK,
                                    _ => InventoryType.DISCARD,
                                };
                                var survival = instanceInfo.Type is not BuildplateInstancesManager.InstanceType.BUILD and not BuildplateInstancesManager.InstanceType.SHARED_BUILD;

                                var response = new PlayerInstanceInfoResponse(
                                    instanceInfo.InstanceId,
                                    inventoryType,
                                    survival,
                                    false
                                );

                                return Json.Serialize(response);
                            }
                        default:
                            return null;
                    }
                }
                catch (Exception exception) when (exception is DbUpdateException or DbUpdateConcurrencyException)
                {
                    LogDatabaseErrorWhileHandlingRequest(exception);
                    return null;
                }
            },
            exception =>
            {
                LogBuildplatesEventBusRequestHandlerError(exception);
                _lifetime.StopApplication();
                return Task.CompletedTask;
            }
        );

    public async ValueTask DisposeAsync()
    {
        _buildplateInstancesManager.InstanceStopped -= OnInstanceStopped;

        if (_requestHandler is not null)
        {
            await _requestHandler.DisposeAsync();
        }
    }

    private void OnInstanceStopped(object? sender, BuildplateInstancesManager.InstanceStoppedEventArgs args)
    {
        foreach (var key in _sessionStartTimes.Keys)
        {
            if (key.InstanceId == args.InstanceId)
            {
                _sessionStartTimes.TryRemove(key, out _);
            }
        }
    }

    private sealed record BuildplateLoadRequest(
        Guid PlayerId,
        Guid BuildplateId
    );

    private sealed record SharedBuildplateLoadRequest(
        Guid SharedBuildplateId
    );

    private sealed record EncounterBuildplateLoadRequest(
        Guid EncounterBuildplateId
    );

    private sealed record BuildplateLoadResponse(
        string ServerDataBase64,
        AdventureRarity? Rarity = null,
        AdventureRarity? ChestRarity = null,
        bool Night = false,
        string? AdventureLogicJson = null,
        int? Size = null,
        int? Offset = null
    );

    private async Task<BuildplateLoadResponse?> HandleLoadAsync(Guid accountId, Guid buildplateId, CancellationToken cancellationToken = default)
    {
        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var buildplate = await earthDb.PlayerBuildplates
            .AsNoTracking()
            .Where(buildplate => buildplate.Id == buildplateId && buildplate.ProfileId == accountId)
            .Select(buildplate => new { buildplate.ServerDataObjectId, })
            .FirstOrDefaultAsync(cancellationToken: cancellationToken);

        if (buildplate is null)
        {
            return null;
        }

        var serverData = await _objectStoreClient.GetMemoryAsync(buildplate.ServerDataObjectId, cancellationToken);
        if (serverData is null)
        {
            LogFailedToGetServerData(buildplate.ServerDataObjectId, buildplateId);
            return null;
        }

        var serverDataBase64 = Convert.ToBase64String(serverData.Value.Span);

        return new BuildplateLoadResponse(serverDataBase64);
    }

    private async Task<BuildplateLoadResponse?> HandleLoadSharedAsync(Guid sharedBuildplateId, CancellationToken cancellationToken = default)
    {
        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var sharedBuildplate = await earthDb.SharedBuildplates
            .AsNoTracking()
            .Where(sharedBuildplate => sharedBuildplate.Id == sharedBuildplateId)
            .Select(sharedBuildplate => new { sharedBuildplate.ServerDataObjectId, })
            .FirstOrDefaultAsync(cancellationToken: cancellationToken);

        if (sharedBuildplate is null)
        {
            return null;
        }

        var serverData = await _objectStoreClient.GetMemoryAsync(sharedBuildplate.ServerDataObjectId, cancellationToken);
        if (serverData is null)
        {
            LogFailedToGetServerDataShared(sharedBuildplate.ServerDataObjectId, sharedBuildplateId);
            return null;
        }

        var serverDataBase64 = Convert.ToBase64String(serverData.Value.Span);

        return new BuildplateLoadResponse(serverDataBase64);
    }

    private async Task<BuildplateLoadResponse?> HandleLoadEncounterAsync(Guid encounterBuildplateId, CancellationToken cancellationToken = default)
    {
        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var encounterBuildplate = await earthDb.EncounterBuildplates
            .AsNoTracking()
            .Where(encounterBuildplate => encounterBuildplate.Id == encounterBuildplateId)
            .Select(encounterBuildplate => new
            {
                encounterBuildplate.ServerDataObjectId,
                encounterBuildplate.Rarity,
                encounterBuildplate.ChestRarity,
                encounterBuildplate.Night,
                encounterBuildplate.AdventureLogicJson,
                encounterBuildplate.Size,
                encounterBuildplate.Offset,
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (encounterBuildplate is null)
        {
            return null;
        }

        var serverData = await _objectStoreClient.GetMemoryAsync(encounterBuildplate.ServerDataObjectId, cancellationToken);
        if (serverData is null)
        {
            LogFailedToGetServerDataEncounter(encounterBuildplate.ServerDataObjectId, encounterBuildplateId);
            return null;
        }

        var serverDataBase64 = Convert.ToBase64String(serverData.Value.Span);

        return new BuildplateLoadResponse(
            serverDataBase64,
            encounterBuildplate.Rarity,
            encounterBuildplate.ChestRarity,
            encounterBuildplate.Night,
            encounterBuildplate.AdventureLogicJson,
            encounterBuildplate.Size,
            encounterBuildplate.Offset
        );
    }

    private async Task<bool> HandleSavedAsync(Guid instanceId, string dataBase64, DateTimeOffset timestamp, CancellationToken cancellationToken = default)
    {
        var instanceInfo = _buildplateInstancesManager.GetInstanceInfo(instanceId);
        if (instanceInfo is null)
        {
            return false;
        }

        if (instanceInfo.Type != BuildplateInstancesManager.InstanceType.BUILD)
        {
            return false;
        }

        var accountId = instanceInfo.PlayerId;
        var buildplateId = instanceInfo.BuildplateId;

        Debug.Assert(accountId is not null);

        byte[] serverData;
        try
        {
            serverData = Convert.FromBase64String(dataBase64);
        }
        catch
        {
            return false;
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var buildplateUnsafeForPreviewGenerator = await earthDb.PlayerBuildplates
            .AsNoTracking()
            .Where(buildplate => buildplate.Id == buildplateId)
            .Select(buildplate => new { buildplate.Night, buildplate.LastModified, })
            .FirstOrDefaultAsync(cancellationToken);

        if (buildplateUnsafeForPreviewGenerator is null)
        {
            return false;
        }

        if (IsStaleSaveTimestamp(buildplateUnsafeForPreviewGenerator.LastModified, timestamp))
        {
            LogSkippingStaleBuildplateSave(buildplateId, timestamp, buildplateUnsafeForPreviewGenerator.LastModified);
            return false;
        }

        serverData = await PersonaMobSkinSnapshotter.SnapshotMissingSkinsAsync(serverData, accountId.Value, earthDb, cancellationToken);

        var preview = await _buildplateInstancesManager.GetBuildplatePreviewAsync(serverData, buildplateUnsafeForPreviewGenerator.Night, cancellationToken);
        if (preview is null)
        {
            LogCouldNotGeneratePreviewForBuildplate();
        }

        var serverDataObjectId = await _objectStoreClient.StoreAsync(serverData, cancellationToken);
        if (serverDataObjectId is null)
        {
            LogFailedToStoreData(buildplateId);
            return false;
        }

        Guid? previewObjectId;
        if (preview is not null)
        {
            previewObjectId = await _objectStoreClient.StoreAsync(Encoding.ASCII.GetBytes(preview), cancellationToken);
            if (previewObjectId is null)
            {
                LogFailedToStorePreview(buildplateId);
            }
        }
        else
        {
            previewObjectId = null;
        }

        var saveLock = _buildplateSaveLocks.GetOrAdd(buildplateId, static _ => new SemaphoreSlim(1, 1));
        await saveLock.WaitAsync(cancellationToken);
        try
        {
            var buildplate = await earthDb.PlayerBuildplates
                .AsTracking()
                .FirstOrDefaultAsync(buildplate => buildplate.Id == buildplateId && buildplate.ProfileId == accountId, cancellationToken);

            if (buildplate is null || IsStaleSaveTimestamp(buildplate.LastModified, timestamp))
            {
                if (buildplate is not null)
                {
                    LogSkippingStaleBuildplateSave(buildplateId, timestamp, buildplate.LastModified);
                }

                await _objectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
                if (previewObjectId is not null)
                {
                    await _objectStoreClient.DeleteAsync(previewObjectId.Value, cancellationToken);
                }

                return false;
            }

            var oldServerDataObjectId = buildplate.ServerDataObjectId;

            buildplate.LastModified = timestamp;
            buildplate.ServerDataObjectId = serverDataObjectId.Value;

            Guid? oldPreviewObjectId;
            if (previewObjectId is not null)
            {
                oldPreviewObjectId = buildplate.PreviewObjectId;
                buildplate.PreviewObjectId = previewObjectId.Value;
            }
            else
            {
                oldPreviewObjectId = null;
            }

            await earthDb.SaveChangesAsync(cancellationToken);

            await _objectStoreClient.DeleteAsync(oldServerDataObjectId, cancellationToken);

            if (!Guid.IsNullOrZero(oldPreviewObjectId))
            {
                await _objectStoreClient.DeleteAsync(oldPreviewObjectId.Value, cancellationToken);
            }

            LogStoredNewSnapshotForBuildplate(buildplateId);

            return true;
        }
        catch (Exception exception) when (exception is DbUpdateException or DbUpdateConcurrencyException)
        {
            LogErrorSavingWorld(exception);

            await _objectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
            if (previewObjectId is not null)
            {
                await _objectStoreClient.DeleteAsync(previewObjectId.Value, cancellationToken);
            }

            throw;
        }
        finally
        {
            saveLock.Release();
        }
    }

    internal static bool IsStaleSaveTimestamp(DateTimeOffset currentLastModified, DateTimeOffset candidateTimestamp)
        => candidateTimestamp < currentLastModified;

    internal static bool IsJoinCodeValid(Guid instanceId, string? joinCode)
        => Guid.TryParse(joinCode, out var suppliedInstanceId) && suppliedInstanceId == instanceId;

    private async Task<PlayerConnectedResponse?> HandlePlayerConnectedAsync(Guid instanceId, PlayerConnectedRequest playerConnectedRequest, DateTimeOffset timestamp, CancellationToken cancellationToken = default)
    {
        if (!IsJoinCodeValid(instanceId, playerConnectedRequest.JoinCode))
        {
            LogPlayerConnectedInvalidJoinCode(instanceId, playerConnectedRequest.Uuid);
            return new PlayerConnectedResponse(false, null, null, null);
        }

        var instanceInfo = _buildplateInstancesManager.GetInstanceInfo(instanceId);

        if (instanceInfo is null || instanceInfo.ShuttingDown)
        {
            LogPlayerConnectedGetInstanceInfoReturnedNull(instanceId);
            return null;
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        InventoryResponse? initialInventoryContents;
        switch (instanceInfo.Type)
        {
            case BuildplateInstancesManager.InstanceType.BUILD:
                {
                    initialInventoryContents = null;
                }

                break;
            case BuildplateInstancesManager.InstanceType.PLAY:
                {
                    var stackableItems = earthDb.StackableItems
                        .AsNoTracking()
                        .Where(item => item.ProfileId == playerConnectedRequest.Uuid)
                        .AsAsyncEnumerable();

                    var nonStackableItems = earthDb.NonStackableItems
                        .AsNoTracking()
                        .Where(item => item.ProfileId == playerConnectedRequest.Uuid)
                        .AsAsyncEnumerable();

                    var hotbar = await earthDb.Hotbars
                        .AsNoTracking()
                        .FirstAsync(hotbar => hotbar.Id == playerConnectedRequest.Uuid, cancellationToken: cancellationToken);

                    initialInventoryContents = new InventoryResponse(
                        await AsyncEnumerable.Concat(
                            stackableItems
                                .Select(item => new InventoryResponseItem(item.ItemId, item.Count, null, 0)),
                            nonStackableItems
                                .Select(instance => new InventoryResponseItem(instance.ItemId, 1, instance.InstanceId, instance.Wear))
                        ).Where(item => item.Count > 0).ToArrayAsync(cancellationToken),
                        [.. hotbar.Items.Select(item => item is { Count: > 0 } ? new InventoryResponseHotbarItem(item.Uuid, item.Count, item.InstanceId) : null)]
                    );
                }

                break;
            case BuildplateInstancesManager.InstanceType.SHARED_BUILD or BuildplateInstancesManager.InstanceType.SHARED_PLAY:
                {
                    var sharedBuildplate = await earthDb.SharedBuildplates
                        .AsNoTracking()
                        .FirstOrDefaultAsync(sharedBuildplate => sharedBuildplate.Id == instanceInfo.BuildplateId, cancellationToken: cancellationToken);

                    if (sharedBuildplate is null)
                    {
                        return null;
                    }

                    initialInventoryContents = new InventoryResponse(
                        [.. Enumerable.Concat(
                            sharedBuildplate.Hotbar
                                .Where(item => item is { Count: > 0, InstanceId: null })
                                .GroupBy(item => item!.Uuid)
                                .ToDictionary(
                                    group => group.Key,
                                    group => group.Sum(item => item!.Count)
                                )
                                .Select(entry => new InventoryResponseItem(entry.Key, entry.Value, null, 0)),
                            sharedBuildplate.Hotbar
                                .Where(item => item is { Count: > 0, InstanceId: not null })
                                .Select(item => new InventoryResponseItem(item!.Uuid, 1, item.InstanceId, item.Wear))
                        )],
                        [.. sharedBuildplate.Hotbar.Select(item => item is { Count: > 0 } ? new InventoryResponseHotbarItem(item.Uuid, item.Count, item.InstanceId) : null)]
                    );
                }

                break;
            case BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE:
                {
                    var hotbar = await earthDb.Hotbars
                        .AsTracking()
                        .FirstAsync(hotbar => hotbar.Id == playerConnectedRequest.Uuid, cancellationToken: cancellationToken);

                    var inventoryResponseHotbar = new InventoryResponseHotbarItem[7];
                    Dictionary<Guid, int> inventoryResponseStackableItems = [];
                    LinkedList<InventoryResponseItem> inventoryResponseNonStackableItems = [];
                    for (var index = 0; index < 7; index++)
                    {
                        var item = hotbar.Items[index];
                        if (item is not null)
                        {
                            if (item.InstanceId is null)
                            {
                                if (item.Count <= 0 || !await InventoryUtils.TakeStackableItemsAsync(earthDb, ResultsEF.Builder.Null, playerConnectedRequest.Uuid, item.Uuid, item.Count, cancellationToken))
                                {
                                    continue;
                                }

                                inventoryResponseStackableItems[item.Uuid] = inventoryResponseStackableItems.GetValueOrDefault(item.Uuid, 0) + item.Count;
                                inventoryResponseHotbar[index] = new InventoryResponseHotbarItem(item.Uuid, item.Count, null);
                            }
                            else
                            {
                                var takenInstances = await InventoryUtils.TakeInstanceItemsAsync(earthDb, ResultsEF.Builder.Null, playerConnectedRequest.Uuid, item.Uuid, [item.InstanceId.Value], cancellationToken);
                                var takenInstance = takenInstances?.FirstOrDefault();
                                if (takenInstance is null)
                                {
                                    continue;
                                }

                                inventoryResponseNonStackableItems.AddLast(new InventoryResponseItem(item.Uuid, 1, item.InstanceId, takenInstance.Wear));
                                inventoryResponseHotbar[index] = new InventoryResponseHotbarItem(item.Uuid, 1, item.InstanceId);
                            }
                        }
                    }

                    await HotbarUtils.LimitToInventoryAsync(earthDb, playerConnectedRequest.Uuid, hotbar, cancellationToken);

                    initialInventoryContents = new InventoryResponse(
                        [
                            .. inventoryResponseStackableItems.Select(entry => new InventoryResponseItem(entry.Key, entry.Value, null, 0)),
                            .. inventoryResponseNonStackableItems
                        ],
                        inventoryResponseHotbar
                    );

                    await earthDb.SaveChangesAsync(cancellationToken);
                }

                break;
            default:
                {
                    // shouldn't happen, safe default
                    LogExpectedBackpackContentsInPlayerDisconnectedRequest(instanceInfo.Type);
                    initialInventoryContents = new InventoryResponse([], new InventoryResponseHotbarItem[7]);
                }

                break;
        }

        var inventoryType = instanceInfo.Type switch
        {
            BuildplateInstancesManager.InstanceType.BUILD => InventoryType.SYNCED,
            BuildplateInstancesManager.InstanceType.PLAY => InventoryType.DISCARD,
            BuildplateInstancesManager.InstanceType.SHARED_BUILD => InventoryType.DISCARD,
            BuildplateInstancesManager.InstanceType.SHARED_PLAY => InventoryType.DISCARD,
            BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE => InventoryType.BACKPACK,
            _ => InventoryType.DISCARD,
        };

        if (instanceInfo.Type is BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE)
        {
            _adventureSessionTracker.GetOrCreateLedger(instanceId, playerConnectedRequest.Uuid);
        }

        _sessionStartTimes[(instanceId, playerConnectedRequest.Uuid)] = timestamp;

        var playerConnectedResponse = new PlayerConnectedResponse(
            true,
            initialInventoryContents,
            inventoryType,
            instanceId
        );

        return playerConnectedResponse;
    }

    private sealed record AdventureMobKilledRequest(
        Guid InstanceId,
        Guid KillerPlayerId,
        string EntityId
    );

    private static readonly Dictionary<string, int> EntityIdToSpawnEggAux = new(StringComparer.OrdinalIgnoreCase)
    {
        ["minecraft:chicken"] = 10,
        ["minecraft:cow"] = 11,
        ["minecraft:pig"] = 12,
        ["minecraft:sheep"] = 13,
        ["minecraft:squid"] = 17,
        ["minecraft:rabbit"] = 18,
        ["minecraft:ocelot"] = 22,
        ["minecraft:polar_bear"] = 28,
        ["minecraft:parrot"] = 30,
        ["minecraft:zombie"] = 32,
        ["minecraft:creeper"] = 33,
        ["minecraft:skeleton"] = 34,
        ["minecraft:spider"] = 35,
        ["minecraft:slime"] = 37,
        ["minecraft:witch"] = 45,
        ["minecraft:salmon"] = 109,
        ["minecraft:tropical_fish"] = 111,
        ["minecraft:tropicalfish"] = 111,
        ["minecraft:persona_mob"] = 250,
        ["genoa:mud_pig"] = 5000,
        ["genoa:cluck_shroom"] = 5001,
        ["genoa:moo_bloom"] = 5002,
        ["genoa:horned_sheep"] = 5003,
        ["genoa:jumbo_rabbit"] = 5004,
        ["genoa:wooly_cow"] = 5005,
        ["genoa:bone_spider"] = 5006,
        ["genoa:jolly_llama"] = 5007,
        ["genoa:glow_squid"] = 5008,
        ["genoa:skeleton_wolf"] = 5009,
        ["genoa:moolip"] = 5010,
        ["genoa:furnace_golem"] = 5011,
        ["genoa:melon_golem"] = 5012,
        ["genoa:tropical_slime"] = 5013,
        ["genoa:albino_cow"] = 5014,
        ["genoa:ashen_cow"] = 5015,
        ["genoa:cream_cow"] = 5016,
        ["genoa:cookie_cow"] = 5017,
        ["genoa:dairy_cow"] = 5018,
        ["genoa:pinto_cow"] = 5019,
        ["genoa:sunset_cow"] = 5020,
        ["genoa:mottled_pig"] = 5021,
        ["genoa:pale_pig"] = 5022,
        ["genoa:piebald_pig"] = 5023,
        ["genoa:pink_footed_pig"] = 5024,
        ["genoa:sooty_pig"] = 5025,
        ["genoa:spotted_pig"] = 5026,
        ["genoa:rainbow_sheep"] = 5027,
        ["genoa:amber_chicken"] = 5028,
        ["genoa:bronzed_chicken"] = 5029,
        ["genoa:gold_crested_chicken"] = 5030,
        ["genoa:midnight_chicken"] = 5031,
        ["genoa:skewbald_chicken"] = 5032,
        ["genoa:stormy_chicken"] = 5033,
        ["genoa:umbra_cow"] = 5034,
        ["genoa:rocky_sheep"] = 5040,
        ["genoa:flecked_sheep"] = 5041,
        ["genoa:inky_sheep"] = 5042,
        ["genoa:patched_sheep"] = 5043,
        ["genoa:fuzzy_sheep"] = 5044,
        ["genoa:long_nosed_sheep"] = 5045,
        ["genoa:freckled_rabbit"] = 5046,
        ["genoa:muddy_foot_rabbit"] = 5047,
        ["genoa:vested_rabbit"] = 5049,
        ["genoa:harelequin_rabbit"] = 5050,
        ["genoa:bold_striped_rabbit"] = 5051,
        ["genoa:fancy_chicken"] = 5055,
        ["genoa:viler_witch"] = 5057,
        ["genoa:lobber_zombie"] = 5058,
        ["genoa:bouldering_zombie"] = 5059,
        ["genoa:oobe_skeleton"] = 5062,
        ["genoa:genoa_slime_quarter"] = 5063,
        ["genoa:genoa_slime_half"] = 5064,
        ["genoa:genoa_slime"] = 5065,
    };

    private async Task HandlePlayerSessionStatsAsync(PlayerSessionStatsRequest request, CancellationToken cancellationToken = default)
    {
        if (request.PlayerId == Guid.Empty)
        {
            return;
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);
        await PlayerStatisticsUtils.IncrementAsync(
            earthDb,
            request.PlayerId,
            blocksPlaced: request.BlocksPlaced,
            toolsBroken: request.ToolsBroken,
            mobsKilled: request.MobsKilled,
            cancellationToken: cancellationToken);
    }

    private void HandleAdventureMobKilled(AdventureMobKilledRequest request)
    {
        var instanceInfo = _buildplateInstancesManager.GetInstanceInfo(request.InstanceId);
        if (instanceInfo is null || instanceInfo.Type is not (BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE))
        {
            return;
        }

        if (!EntityIdToSpawnEggAux.TryGetValue(request.EntityId, out var spawnEggAux))
        {
            return;
        }

        var mobItem = _catalog.ItemsCatalog.Items.FirstOrDefault(item =>
            item.Type is Catalog.ItemsCatalogR.ItemType.MOB && item.Aux == spawnEggAux);
        if (mobItem is null)
        {
            return;
        }

        var encounterXp = mobItem.Experience?.Encounter ?? 0;
        _adventureSessionTracker.RecordMobKill(request.InstanceId, request.KillerPlayerId, mobItem.Id, encounterXp);
    }

    private sealed record AdventureChestOpenedRequest(
        Guid InstanceId,
        Guid BreakerPlayerId,
        Guid[]? ParticipantPlayerIds,
        AdventureRarity? ChestRarity
    );

    private sealed record AdventureChestOpenedResponse(
        bool Accepted,
        AdventureRarity ChestRarity,
        Dictionary<Guid, AdventureChestPlayerReward> PlayerRewards
    );

    private sealed record AdventureChestPlayerReward(
        int Xp,
        int Rubies,
        PlayerDisconnectedResponse.ChestRewardItem[] Items
    );

    private async Task<AdventureChestOpenedResponse?> HandleAdventureChestOpenedAsync(AdventureChestOpenedRequest request, DateTimeOffset timestamp, CancellationToken cancellationToken = default)
    {
        var instanceInfo = _buildplateInstancesManager.GetInstanceInfo(request.InstanceId);
        if (instanceInfo is null || instanceInfo.Type is not BuildplateInstancesManager.InstanceType.ENCOUNTER and not BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE)
        {
            return null;
        }

        var session = _adventureSessionTracker.GetOrCreateSession(request.InstanceId);
        lock (session.Gate)
        {
            if (session.ChestOpened)
            {
                return new AdventureChestOpenedResponse(false, session.OpenedChestRarity ?? AdventureRarity.COMMON, []);
            }

            session.ChestOpened = true;
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var encounterBuildplate = await earthDb.EncounterBuildplates
            .AsNoTracking()
            .Where(encounter => encounter.Id == instanceInfo.BuildplateId)
            .Select(encounter => new { encounter.ChestRarity, })
            .FirstOrDefaultAsync(cancellationToken);
        var chestRarity = encounterBuildplate?.ChestRarity ?? request.ChestRarity ?? AdventureRarity.COMMON;

        lock (session.Gate)
        {
            session.OpenedChestRarity = chestRarity;
        }

        if (instanceInfo.Type is BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE && instanceInfo.EncounterId is { } activeAdventureId)
        {
            await earthDb.PlayerActiveAdventures
                .Where(activeAdventure => activeAdventure.Id == activeAdventureId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(activeAdventure => activeAdventure.IsDirty, true)
                    .SetProperty(activeAdventure => activeAdventure.ChestOpened, true), cancellationToken);
        }

        var rawParticipants = request.ParticipantPlayerIds is { Length: > 0 }
            ? request.ParticipantPlayerIds.Distinct().ToArray()
            : [request.BreakerPlayerId];
        var participants = rawParticipants
            .Where(playerId => _buildplateInstancesManager.GetInstanceIdForPlayer(playerId) == request.InstanceId)
            .ToArray();

        var playerRewards = new Dictionary<Guid, AdventureChestPlayerReward>();
        foreach (var playerId in participants)
        {
            var boosts = await earthDb.Boosts
                .AsNoTracking()
                .FirstOrDefaultAsync(boosts => boosts.Id == playerId, cancellationToken);

            var xpBonus = 0;
            if (boosts is not null)
            {
                foreach (var effect in Common.Utils.BoostUtils.GetActiveEffects(boosts, timestamp, _catalog))
                {
                    if (effect.Type is CICIBIEType.ADVENTURE_XP)
                    {
                        xpBonus += effect.Value;
                    }
                }
            }

            var staged = AdventureSessionTracker.RollChestLoot(chestRarity, _staticData.AdventureLootTables, _catalog, xpBonus);
            var ledger = _adventureSessionTracker.GetOrCreateLedger(request.InstanceId, playerId);
            ledger.PendingChestRewards = staged;

            playerRewards[playerId] = new AdventureChestPlayerReward(
                staged.Xp,
                staged.Rubies,
                [.. staged.Items.Select(kv => new PlayerDisconnectedResponse.ChestRewardItem(kv.Key, kv.Value))]
            );
        }

        return new AdventureChestOpenedResponse(true, chestRarity, playerRewards);
    }

    private async Task<PlayerDisconnectedResponse?> HandlePlayerDisconnectedAsync(Guid instanceId, PlayerDisconnectedRequest playerDisconnectedRequest, DateTimeOffset timestamp, CancellationToken cancellationToken = default)
    {
        var instanceInfo = _buildplateInstancesManager.GetInstanceInfo(instanceId);
        if (instanceInfo is null)
        {
            _sessionStartTimes.TryRemove((instanceId, playerDisconnectedRequest.PlayerId), out _);
            return null;
        }

        var isAdventure = instanceInfo.Type is BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE;
        var hasDied = playerDisconnectedRequest.HasDied;
        AdventureSessionTracker.StagedChestRewards? pendingChestRewards = null;
        Dictionary<Guid, int> mobsKilled = [];
        var baseMobsKilledXp = 0;

        if (isAdventure && _adventureSessionTracker.TryGetSession(instanceId, out var session) && session is not null && session.Players.TryRemove(playerDisconnectedRequest.PlayerId, out var ledger))
        {
            hasDied |= ledger.HasDied;
            pendingChestRewards = ledger.PendingChestRewards;
            foreach (var (mobId, killCount) in ledger.MobsKilled)
            {
                if (killCount > 0)
                {
                    mobsKilled[mobId] = killCount;
                }
            }

            lock (ledger.MobKillGate)
            {
                baseMobsKilledXp = ledger.MobsKilledXp;
            }
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        List<PlayerDisconnectedResponse.RewardSummaryItem> rewardSummary = [];
        List<PlayerDisconnectedResponse.ChestRewardItem> chestRewardItems = [];
        var wireChestRarity = AdventureSessionTracker.ChestRarityNone;
        List<Guid> activeAdventureBoostIds = [];
        var mobsKilledXp = 0;
        var boostBonusXp = 0;
        long collectedBlocksFromBackpack = 0;
        long collectedMobsFromBackpack = 0;

        if (isAdventure)
        {
            var results = new ResultsEF.Builder();
            const float maxHealth = 20.0f;

            var boosts = await earthDb.Boosts
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == playerDisconnectedRequest.PlayerId, cancellationToken);

            var adventureXpPercentBonus = 0;
            var hasRetentionBackpack = false;
            var hasRetentionHotbar = false;
            var hasRetentionXp = false;

            if (boosts is not null)
            {
                foreach (var activeBoost in Common.Utils.BoostUtils.GetActiveBoostsWithInfo(boosts, timestamp, _catalog))
                {
                    var isAdventureBoost = false;
                    foreach (var effect in activeBoost.BoostInfo.Effects)
                    {
                        switch (effect.Type)
                        {
                            case CICIBIEType.ADVENTURE_XP:
                                adventureXpPercentBonus += effect.Value;
                                isAdventureBoost = true;
                                break;
                            case CICIBIEType.DEFENSE:
                            case CICIBIEType.EATING:
                            case CICIBIEType.HEALTH:
                            case CICIBIEType.MINING_SPEED:
                            case CICIBIEType.STRENGTH:
                                isAdventureBoost = true;
                                break;
                            case CICIBIEType.RETENTION_BACKPACK:
                                hasRetentionBackpack = true;
                                isAdventureBoost = true;
                                break;
                            case CICIBIEType.RETENTION_HOTBAR:
                                hasRetentionHotbar = true;
                                isAdventureBoost = true;
                                break;
                            case CICIBIEType.RETENTION_XP:
                                hasRetentionXp = true;
                                isAdventureBoost = true;
                                break;
                        }
                    }

                    if (isAdventureBoost && !activeAdventureBoostIds.Contains(activeBoost.ItemId))
                    {
                        activeAdventureBoostIds.Add(activeBoost.ItemId);
                    }
                }
            }

            var keepBackpack = !hasDied || _keepInventoryOnAdventureDeath || hasRetentionBackpack;
            var keepHotbar = !hasDied || _keepInventoryOnAdventureDeath || hasRetentionHotbar;
            var keepXp = !hasDied || _keepInventoryOnAdventureDeath || hasRetentionXp;

            var profile = await earthDb.Profiles
                .AsTracking()
                .FirstOrDefaultAsync(profile => profile.Id == playerDisconnectedRequest.PlayerId, cancellationToken);

            profile?.Health = hasDied ? (int)maxHealth : (int)float.Round(float.Clamp(playerDisconnectedRequest.Health, 1.0f, maxHealth));

            var adventureRewards = new Rewards();
            var totalSummaryXp = 0;

            if (keepXp && baseMobsKilledXp > 0)
            {
                mobsKilledXp = baseMobsKilledXp;
                var mobBoostXp = adventureXpPercentBonus > 0 ? baseMobsKilledXp * adventureXpPercentBonus / 100 : 0;
                boostBonusXp += mobBoostXp;
                totalSummaryXp += mobsKilledXp + mobBoostXp;
                adventureRewards.AddExperiencePoints(mobsKilledXp + mobBoostXp);

                var mobXpRewards = new Rewards();
                mobXpRewards.AddExperiencePoints(mobsKilledXp + mobBoostXp);
                await mobXpRewards.ToRedeemQueryAsync(earthDb, results, _objectStoreClient, playerDisconnectedRequest.PlayerId, timestamp, _staticData, _challengeService, cancellationToken: cancellationToken);
            }

            if (keepBackpack || keepHotbar)
            {
                var backpackContents = playerDisconnectedRequest.BackpackContents;
                if (backpackContents is null)
                {
                    LogExpectedBackpackContentsInPlayerDisconnectedRequest();
                }
                else
                {
                    var hotbar = await earthDb.Hotbars
                        .AsTracking()
                        .FirstAsync(hotbar => hotbar.Id == playerDisconnectedRequest.PlayerId, cancellationToken: cancellationToken);

                    LinkedList<Guid> unlockedJournalItems = [];
                    Dictionary<Guid, int> collectedBackpackItems = [];

                    IEnumerable<InventoryResponseItem> itemsToRestore;
                    if (keepBackpack)
                    {
                        itemsToRestore = backpackContents.Items;
                    }
                    else
                    {
                        // Only keep hotbar items on death when RETENTION_HOTBAR is active
                        var hotbarInstanceIds = backpackContents.Hotbar
                            .Where(h => h?.InstanceId is not null)
                            .Select(h => h!.InstanceId!.Value)
                            .ToHashSet();
                        var hotbarStackCounts = backpackContents.Hotbar
                            .Where(h => h is { InstanceId: null, Count: > 0 })
                            .GroupBy(h => h!.Id)
                            .ToDictionary(g => g.Key, g => g.Sum(h => h!.Count));

                        var filtered = new List<InventoryResponseItem>();
                        foreach (var item in backpackContents.Items)
                        {
                            if (item.InstanceId is not null)
                            {
                                if (hotbarInstanceIds.Contains(item.InstanceId.Value))
                                {
                                    filtered.Add(item);
                                }
                            }
                            else if (hotbarStackCounts.TryGetValue(item.Id, out var allowedCount) && allowedCount > 0)
                            {
                                var take = int.Min(item.Count, allowedCount);
                                hotbarStackCounts[item.Id] = allowedCount - take;
                                filtered.Add(item with { Count = take });
                            }
                        }

                        itemsToRestore = filtered;
                    }

                    foreach (var item in itemsToRestore)
                    {
                        var catalogItem = _catalog.ItemsCatalog.GetItem(item.Id);
                        if (catalogItem is null)
                        {
                            LogBackpackContentsContainedItemThatIsNotInItemCatalog();
                            continue;
                        }

                        if (!catalogItem.Stackable && item.InstanceId is null)
                        {
                            LogBackpackContentsContainedNonStackableItemWithoutInstanceId();
                            continue;
                        }

                        if (catalogItem.Stackable)
                        {
                            await InventoryUtils.AddStackableItemsAsync(earthDb, results, playerDisconnectedRequest.PlayerId, item.Id, item.Count, cancellationToken);
                            adventureRewards.AddItem(item.Id, item.Count);
                            collectedBackpackItems[item.Id] = collectedBackpackItems.GetValueOrDefault(item.Id) + item.Count;
                        }
                        else
                        {
                            Debug.Assert(item.InstanceId is not null);

                            await InventoryUtils.AddInstanceItemsAsync(earthDb, results, [new NonStackableItemInstanceEF(playerDisconnectedRequest.PlayerId, item.Id, item.InstanceId.Value, item.Wear)], cancellationToken);
                            adventureRewards.AddItem(item.Id, 1);
                            collectedBackpackItems[item.Id] = collectedBackpackItems.GetValueOrDefault(item.Id) + 1;
                        }

                        if (await JournalUtils.AddCollectedItemAsync(earthDb, results, playerDisconnectedRequest.PlayerId, item.Id, timestamp, item.Count, cancellationToken) is 0)
                        {
                            if (catalogItem.JournalEntry is not null)
                            {
                                unlockedJournalItems.AddLast(item.Id);
                            }
                        }
                    }

                    foreach (var (itemId, count) in collectedBackpackItems)
                    {
                        if (keepBackpack)
                        {
                            rewardSummary.Add(new PlayerDisconnectedResponse.RewardSummaryItem(2, count, itemId));
                        }

                        await _challengeService.TrackObjectiveProgressAsync(earthDb, playerDisconnectedRequest.PlayerId, ObjectiveTypeEF.CollectItem, itemId, count, results, cancellationToken);
                    }

                    (collectedBlocksFromBackpack, collectedMobsFromBackpack) = PlayerStatisticsUtils.CountCollectedBlocksAndMobs(collectedBackpackItems, _catalog.ItemsCatalog);

                    if (keepHotbar)
                    {
                        for (var index = 0; index < 7; index++)
                        {
                            var hotbarItem = backpackContents.Hotbar[index];
                            if (hotbarItem is not null)
                            {
                                hotbar.Items[index] = new HotbarEF.Item(hotbarItem.Id, hotbarItem.Count, hotbarItem.InstanceId);
                            }
                        }
                    }

                    await HotbarUtils.LimitToInventoryAsync(earthDb, playerDisconnectedRequest.PlayerId, hotbar, cancellationToken);

                    await earthDb.SaveChangesAsync(cancellationToken);

                    if (keepBackpack && pendingChestRewards is not null)
                    {
                        var chestRewardsObj = pendingChestRewards.ToRewards();
                        await chestRewardsObj.ToRedeemQueryAsync(earthDb, results, _objectStoreClient, playerDisconnectedRequest.PlayerId, timestamp, _staticData, _challengeService, cancellationToken: cancellationToken);
                        wireChestRarity = AdventureSessionTracker.ToWireChestRarity(pendingChestRewards.ChestRarity);

                        if (pendingChestRewards.Rubies > 0)
                        {
                            rewardSummary.Add(new PlayerDisconnectedResponse.RewardSummaryItem(0, pendingChestRewards.Rubies, Guid.Empty));
                            adventureRewards.AddRubies(pendingChestRewards.Rubies);
                        }

                        if (pendingChestRewards.Xp > 0)
                        {
                            totalSummaryXp += pendingChestRewards.Xp;
                            boostBonusXp += pendingChestRewards.BoostBonusXp;
                            adventureRewards.AddExperiencePoints(pendingChestRewards.Xp);
                        }

                        foreach (var (itemId, count) in pendingChestRewards.Items)
                        {
                            rewardSummary.Add(new PlayerDisconnectedResponse.RewardSummaryItem(2, count, itemId));
                            chestRewardItems.Add(new PlayerDisconnectedResponse.ChestRewardItem(itemId, count));
                            adventureRewards.AddItem(itemId, count);
                            await _challengeService.TrackObjectiveProgressAsync(earthDb, playerDisconnectedRequest.PlayerId, ObjectiveTypeEF.CollectItem, itemId, count, results, cancellationToken);
                        }
                    }

                    foreach (var itemId in unlockedJournalItems)
                    {
                        await TokenUtils.AddTokenAsync(earthDb, results, new JournalItemUnlockedTokenEF(playerDisconnectedRequest.PlayerId, itemId), cancellationToken);
                    }

                    if (unlockedJournalItems.Count > 0)
                    {
                        await _challengeService.TrackObjectiveProgressAsync(earthDb, playerDisconnectedRequest.PlayerId, ObjectiveTypeEF.JournalItemUnlocked, [.. unlockedJournalItems], results, cancellationToken);
                    }
                }
            }
            else
            {
                await earthDb.SaveChangesAsync(cancellationToken);
            }

            if (totalSummaryXp > 0)
            {
                rewardSummary.Add(new PlayerDisconnectedResponse.RewardSummaryItem(1, totalSummaryXp, Guid.Empty));
            }

            foreach (var (mobItemId, killCount) in mobsKilled)
            {
                await _challengeService.TrackObjectiveProgressAsync(earthDb, playerDisconnectedRequest.PlayerId, ObjectiveTypeEF.DefeatMob, mobItemId, killCount, results, cancellationToken);
            }

            await ActivityLogUtils.AddEntryAsync(earthDb, results, playerDisconnectedRequest.PlayerId, new AdventurePlayedEntryEF(playerDisconnectedRequest.PlayerId, timestamp, adventureRewards.ToDBRewardsModel()), cancellationToken);
            await _challengeService.TrackObjectiveProgressAsync(earthDb, playerDisconnectedRequest.PlayerId, ObjectiveTypeEF.AdventurePlayed, null, 1, null, results, cancellationToken);
            await TokenUtils.AddTokenAsync(
                earthDb,
                results,
                new AdventureRewardTokenEF(playerDisconnectedRequest.PlayerId, instanceId, hasDied, (keepBackpack ? pendingChestRewards?.ToRewards() ?? new Rewards() : new Rewards()).ToDBRewardsModel()),
                cancellationToken
            );

            if (instanceInfo.Type is BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE
                && instanceInfo.EncounterId is { } activeAdventureId
                && !hasDied
                && pendingChestRewards is not null)
            {
                await earthDb.PlayerActiveAdventures
                    .Where(activeAdventure => activeAdventure.Id == activeAdventureId)
                    .ExecuteDeleteAsync(cancellationToken);

                if (instanceInfo.PlayerId is not null && instanceInfo.PlayerId == playerDisconnectedRequest.PlayerId)
                {
                    LogHostPlayerDisconnectedStoppingInstance(playerDisconnectedRequest.PlayerId, instanceId);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
                            await _buildplateInstancesManager.StopInstanceAsync(instanceId, CancellationToken.None);
                        }
                        catch (Exception exception)
                        {
                            LogFailedToStopInstanceAfterHostDisconnect(exception, instanceId);
                        }
                    }, CancellationToken.None);
                }
            }
        }

        if (!isAdventure && instanceInfo.PlayerId is not null && instanceInfo.PlayerId == playerDisconnectedRequest.PlayerId)
        {
            LogHostPlayerDisconnectedStoppingInstance(playerDisconnectedRequest.PlayerId, instanceId);
            _ = Task.Run(async () =>
            {
                try
                {
                    await _buildplateInstancesManager.StopInstanceAsync(instanceId, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    LogFailedToStopInstanceAfterHostDisconnect(exception, instanceId);
                }
            }, CancellationToken.None);
        }

        var buildplateSeconds = _sessionStartTimes.TryRemove((instanceId, playerDisconnectedRequest.PlayerId), out var connectedAt)
            ? (long)double.Max(0, (timestamp - connectedAt).TotalSeconds)
            : 0L;

        await PlayerStatisticsUtils.IncrementAsync(
            earthDb,
            playerDisconnectedRequest.PlayerId,
            blocksCollected: collectedBlocksFromBackpack,
            buildplateSeconds: buildplateSeconds,
            adventuresPlayed: isAdventure ? 1 : 0,
            mobsCollected: collectedMobsFromBackpack,
            cancellationToken: cancellationToken);

        var versions = await earthDb.ProfileVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(versions => versions.Id == playerDisconnectedRequest.PlayerId, cancellationToken);

        return new PlayerDisconnectedResponse(
            BuildplatesStreamVersion: versions?.Buildplates,
            ChallengesStreamVersion: versions?.Challenges,
            ProfilesStreamVersion: versions?.Profile,
            CraftingStreamVersion: versions?.Crafting,
            InventoryStreamVersion: versions?.Inventory,
            SmeltingStreamVersion: versions?.Smelting,
            TokensStreamVersion: versions?.Tokens,
            RewardSummary: rewardSummary.Count > 0 ? [.. rewardSummary] : null,
            CollectedItems: mobsKilled.Count > 0 ? mobsKilled : null,
            AdventureChestRewards: chestRewardItems.Count > 0 ? [.. chestRewardItems] : null,
            AdventureChestRarity: wireChestRarity,
            RewardedTokens: activeAdventureBoostIds.Count > 0 ? [.. activeAdventureBoostIds] : null,
            BrokenBlocks: null,
            HasDied: hasDied,
            MobsKilledXp: mobsKilledXp,
            BoostBonusXp: boostBonusXp
        );
    }

    private async Task<bool?> HandlePlayerDeadAsync(Guid instanceId, Guid playerId, DateTimeOffset currentTime, CancellationToken cancellationToken = default)
    {
        var instanceInfo = _buildplateInstancesManager.GetInstanceInfo(instanceId);
        if (instanceInfo is null)
        {
            return null;
        }

        var respawn = instanceInfo.Type is BuildplateInstancesManager.InstanceType.BUILD or BuildplateInstancesManager.InstanceType.SHARED_BUILD;
        if (!respawn)
        {
            if (instanceInfo.Type is BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE)
            {
                _adventureSessionTracker.MarkPlayerDead(instanceId, playerId);
            }

            await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);
            await ActivityLogUtils.AddEntryAsync(earthDb, ResultsEF.Builder.Null, playerId, new PlayerDiedEntryEF(playerId, currentTime), cancellationToken);
            await PlayerStatisticsUtils.IncrementAsync(earthDb, playerId, deaths: 1, cancellationToken: cancellationToken);
        }

        return respawn;
    }

    private sealed record EffectInfo(
        DateTimeOffset EndTime,
        Catalog.ItemsCatalogR.Item.BoostEffect Effect
    );

    private async Task<InitialPlayerStateResponse?> HandleGetInitialPlayerStateAsync(Guid instanceId, Guid accountId, DateTimeOffset currentTime, CancellationToken cancellationToken = default)
    {
        var instanceInfo = _buildplateInstancesManager.GetInstanceInfo(instanceId);

        if (instanceInfo is null)
        {
            return null;
        }

        var (useHealth, useBoosts) = instanceInfo.Type switch
        {
            BuildplateInstancesManager.InstanceType.BUILD => (false, false),
            BuildplateInstancesManager.InstanceType.PLAY => (false, true),
            BuildplateInstancesManager.InstanceType.SHARED_BUILD => (false, false),
            BuildplateInstancesManager.InstanceType.SHARED_PLAY => (false, true),
            BuildplateInstancesManager.InstanceType.ENCOUNTER or BuildplateInstancesManager.InstanceType.PLAYER_ADVENTURE => (true, true),
            _ => (false, false),
        };

        if (!useHealth && !useBoosts)
        {
            return new InitialPlayerStateResponse(20.0f, []);
        }
        else
        {
            if (!useBoosts)
            {
                throw new UnreachableException();
            }

            await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

            var profileHealth = await earthDb.Profiles
                .AsNoTracking()
                .Where(profile => profile.Id == accountId)
                .Select(profile => profile.Health)
                .FirstAsync(cancellationToken: cancellationToken);

            var boosts = await earthDb.Boosts
                .AsNoTracking()
                .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

            var maxHealth = (float)Common.Utils.BoostUtils.GetMaxPlayerHealth(boosts, currentTime, _catalog);

            return new InitialPlayerStateResponse(
                useHealth ? float.Min(profileHealth, maxHealth) : maxHealth,
                [.. Common.Utils.BoostUtils.GetActiveBoostsWithInfo(boosts, currentTime, _catalog)
                .SelectMany(activeBoost => activeBoost.BoostInfo.Effects.Select(effect => new EffectInfo(activeBoost.EndTime, effect)))
                .Where(effectInfo => effectInfo.Effect.Type is CICIBIEType.ADVENTURE_XP or CICIBIEType.DEFENSE or CICIBIEType.EATING or CICIBIEType.HEALTH or CICIBIEType.MINING_SPEED or CICIBIEType.STRENGTH)
                .Select(effectInfo => new InitialPlayerStateResponse.BoostStatusEffect(
                    effectInfo.Effect.Type switch
                    {
                        CICIBIEType.ADVENTURE_XP => InitialPlayerStateResponse.BoostStatusEffectType.ADVENTURE_XP,
                        CICIBIEType.DEFENSE => InitialPlayerStateResponse.BoostStatusEffectType.DEFENSE,
                        CICIBIEType.EATING => InitialPlayerStateResponse.BoostStatusEffectType.EATING,
                        CICIBIEType.HEALTH => InitialPlayerStateResponse.BoostStatusEffectType.HEALTH,
                        CICIBIEType.MINING_SPEED => InitialPlayerStateResponse.BoostStatusEffectType.MINING_SPEED,
                        CICIBIEType.STRENGTH => InitialPlayerStateResponse.BoostStatusEffectType.STRENGTH,
                        _ => throw new UnreachableException(),
                    },
                    effectInfo.Effect.Value,
                    long.Max(0, (long)(effectInfo.EndTime - currentTime).TotalMilliseconds)
                ))]
            );
        }
    }

#pragma warning disable IDE0060 // Remove unused parameter
    private async Task<InventoryResponse?> HandleGetInventoryAsync(Guid instanceId, Guid requestedInventoryAccountId, CancellationToken cancellationToken = default)
#pragma warning restore IDE0060 // Remove unused parameter
    {
        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var stackableItems = earthDb.StackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == requestedInventoryAccountId)
            .AsAsyncEnumerable();

        var nonStackableItems = earthDb.NonStackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == requestedInventoryAccountId)
            .AsAsyncEnumerable();

        var hotbar = await earthDb.Hotbars
            .AsNoTracking()
            .FirstAsync(hotbar => hotbar.Id == requestedInventoryAccountId, cancellationToken: cancellationToken);

        return new InventoryResponse(
            await AsyncEnumerable.Concat(
                stackableItems
                    .Select(item => new InventoryResponseItem(item.ItemId, item.Count, null, 0)),
                nonStackableItems
                    .Select(instance => new InventoryResponseItem(instance.ItemId, 1, instance.InstanceId, instance.Wear))
            ).Where(item => item.Count > 0).ToArrayAsync(cancellationToken),
            [.. hotbar.Items.Select(item => item is { Count: > 0 } ? new InventoryResponseHotbarItem(item.Uuid, item.Count, item.InstanceId) : null)]
        );
    }

    private bool IsSyncedBuildInstanceForPlayer(Guid instanceId, Guid playerId)
    {
        var instanceInfo = _buildplateInstancesManager.GetInstanceInfo(instanceId);
        return instanceInfo is not null
            && !instanceInfo.ShuttingDown
            && instanceInfo.Type is BuildplateInstancesManager.InstanceType.BUILD
            && _buildplateInstancesManager.GetInstanceIdForPlayer(playerId) == instanceId;
    }

    private async Task<bool> HandleInventoryAddAsync(Guid instanceId, InventoryAddItemMessage inventoryAddItemMessage, DateTimeOffset timestamp, CancellationToken cancellationToken = default)
    {
        if (!IsSyncedBuildInstanceForPlayer(instanceId, inventoryAddItemMessage.PlayerId))
        {
            return false;
        }

        var catalogItem = _catalog.ItemsCatalog.GetItem(inventoryAddItemMessage.ItemId);
        if (catalogItem is null)
        {
            return false;
        }

        if (catalogItem.Stackable)
        {
            if (inventoryAddItemMessage.Count <= 0)
            {
                return false;
            }
        }
        else if (inventoryAddItemMessage.InstanceId is null || inventoryAddItemMessage.Wear < 0)
        {
            return false;
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        if (catalogItem.Stackable)
        {
            await InventoryUtils.AddStackableItemsAsync(earthDb, ResultsEF.Builder.Null, inventoryAddItemMessage.PlayerId, inventoryAddItemMessage.ItemId, inventoryAddItemMessage.Count, cancellationToken);
        }
        else
        {
            await InventoryUtils.AddInstanceItemsAsync(earthDb, ResultsEF.Builder.Null, [new NonStackableItemInstanceEF(inventoryAddItemMessage.PlayerId, inventoryAddItemMessage.ItemId, inventoryAddItemMessage.InstanceId!.Value, inventoryAddItemMessage.Wear)], cancellationToken);
        }

        var journalItemUnlocked = false;
        if (await JournalUtils.AddCollectedItemAsync(earthDb, ResultsEF.Builder.Null, inventoryAddItemMessage.PlayerId, inventoryAddItemMessage.ItemId, timestamp, inventoryAddItemMessage.Count, cancellationToken) == 0)
        {
            if (catalogItem.JournalEntry is not null)
            {
                journalItemUnlocked = true;
            }
        }

        await earthDb.SaveChangesAsync(cancellationToken);

        if (journalItemUnlocked)
        {
            await TokenUtils.AddTokenAsync(earthDb, ResultsEF.Builder.Null, new JournalItemUnlockedTokenEF(inventoryAddItemMessage.PlayerId, inventoryAddItemMessage.ItemId), cancellationToken);
            await _challengeService.TrackObjectiveProgressAsync(earthDb, inventoryAddItemMessage.PlayerId, ObjectiveTypeEF.JournalItemUnlocked, inventoryAddItemMessage.ItemId, 1, ResultsEF.Builder.Null, cancellationToken);
        }

        return true;
    }

    private async Task<object> HandleInventoryRemoveAsync(Guid instanceId, InventoryRemoveItemRequest inventoryRemoveItemRequest, CancellationToken cancellationToken = default)
    {
        if (!IsSyncedBuildInstanceForPlayer(instanceId, inventoryRemoveItemRequest.PlayerId))
        {
            return inventoryRemoveItemRequest.InstanceId is not null ? false : 0;
        }

        if (inventoryRemoveItemRequest.InstanceId is null && inventoryRemoveItemRequest.Count <= 0)
        {
            return 0;
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var hotbar = await earthDb.Hotbars
            .AsTracking()
            .FirstAsync(hotbar => hotbar.Id == inventoryRemoveItemRequest.PlayerId, cancellationToken: cancellationToken);

        object result;
        if (inventoryRemoveItemRequest.InstanceId is not null)
        {
            if (await InventoryUtils.TakeInstanceItemsAsync(earthDb, ResultsEF.Builder.Null, inventoryRemoveItemRequest.PlayerId, inventoryRemoveItemRequest.ItemId, [inventoryRemoveItemRequest.InstanceId.Value], cancellationToken) is null)
            {
                LogBuildplateInstanceAttemptedToRemoveItemFromPlayerThatIsNotInInventory(instanceId, inventoryRemoveItemRequest.ItemId, inventoryRemoveItemRequest.InstanceId.Value.ToString(), inventoryRemoveItemRequest.PlayerId);
                result = false;
            }
            else
            {
                result = true;
            }
        }
        else
        {
            if (await InventoryUtils.TakeStackableItemsAsync(earthDb, ResultsEF.Builder.Null, inventoryRemoveItemRequest.PlayerId, inventoryRemoveItemRequest.ItemId, inventoryRemoveItemRequest.Count, cancellationToken))
            {
                result = inventoryRemoveItemRequest.Count;
            }
            else
            {
                var count = (await earthDb.StackableItems
                    .AsNoTracking()
                    .FirstOrDefaultAsync(item => item.ProfileId == inventoryRemoveItemRequest.PlayerId && item.ItemId == inventoryRemoveItemRequest.ItemId, cancellationToken))?.Count ?? 0;
                if (!await InventoryUtils.TakeStackableItemsAsync(earthDb, ResultsEF.Builder.Null, inventoryRemoveItemRequest.PlayerId, inventoryRemoveItemRequest.ItemId, count, cancellationToken))
                {
                    count = 0;
                }

                LogBuildplateInstanceAttemptedToRemoveItemFromPlayerThatIsNotInInventory(instanceId, inventoryRemoveItemRequest.ItemId, (inventoryRemoveItemRequest.Count - count).ToString(CultureInfo.InvariantCulture), inventoryRemoveItemRequest.PlayerId);
                result = count;
            }
        }

        await HotbarUtils.LimitToInventoryAsync(earthDb, inventoryRemoveItemRequest.PlayerId, hotbar, cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);

        return result;
    }

    private async Task<bool> HandleInventoryUpdateWearAsync(Guid instanceId, InventoryUpdateItemWearMessage inventoryUpdateItemWearMessage, CancellationToken cancellationToken = default)
    {
        if (!IsSyncedBuildInstanceForPlayer(instanceId, inventoryUpdateItemWearMessage.PlayerId) || inventoryUpdateItemWearMessage.Wear < 0)
        {
            return false;
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var updatedRows = await earthDb.NonStackableItems
            .Where(item => item.ProfileId == inventoryUpdateItemWearMessage.PlayerId && item.ItemId == inventoryUpdateItemWearMessage.ItemId && item.InstanceId == inventoryUpdateItemWearMessage.InstanceId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Wear, inventoryUpdateItemWearMessage.Wear), cancellationToken);

        if (updatedRows is 0)
        {
            LogBuildplateInstanceAttemptedToUpdateItemWearForItemPlayerThatIsNotInInventory(instanceId, inventoryUpdateItemWearMessage.ItemId, inventoryUpdateItemWearMessage.InstanceId, inventoryUpdateItemWearMessage.PlayerId);
        }

        return true;
    }

#pragma warning disable IDE0060 // Remove unused parameter
    private async Task<bool> HandleInventorySetHotbarAsync(Guid instanceId, InventorySetHotbarMessage inventorySetHotbarMessage, CancellationToken cancellationToken = default)
#pragma warning restore IDE0060 // Remove unused parameter
    {
        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);

        var hotbar = await earthDb.Hotbars
            .AsTracking()
            .FirstAsync(hotbar => hotbar.Id == inventorySetHotbarMessage.PlayerId, cancellationToken: cancellationToken);

        for (var index = 0; index < hotbar.Items.Length; index++)
        {
            var item = inventorySetHotbarMessage.Items[index];
            hotbar.Items[index] = item is not null ? new HotbarEF.Item(item.ItemId, item.Count, item.InstanceId) : null;
        }

        await HotbarUtils.LimitToInventoryAsync(earthDb, inventorySetHotbarMessage.PlayerId, hotbar, cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);

        return true;
    }

    private static RequestWithInstanceId<T>? ReadRequest<T>(string str)
    {
        try
        {
            var request = Json.Deserialize<RequestWithInstanceId<T>>(str);
            if (request is null || request.InstanceId == Guid.Empty || EqualityComparer<T>.Default.Equals(request.Request, default))
            {
                return null;
            }

            return request;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static T? ReadRawRequest<T>(string str, ILogger logger)
    {
        try
        {
            var request = Json.Deserialize<T>(str);
            return request;
        }
        catch (Exception exception)
        {
            LogBadJsonInBuildplatesEventBusRequest(logger, exception);
            return default;
        }
    }

    private sealed record RequestWithInstanceId<T>(
        Guid InstanceId,
        T Request
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "Database error while handling request")]
    private partial void LogDatabaseErrorWhileHandlingRequest(Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Buildplates event bus request handler error")]
    private partial void LogBuildplatesEventBusRequestHandlerError(Exception? exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "World data object {ServerDataObjectId} for buildplate {BuildplateId} could not be loaded from object store")]
    private partial void LogFailedToGetServerData(Guid ServerDataObjectId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "World data object {ServerDataObjectId} for shared buildplate {BuildplateId} could not be loaded from object store")]
    private partial void LogFailedToGetServerDataShared(Guid ServerDataObjectId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "World data object {ServerDataObjectId} for encounter buildplate {BuildplateId} could not be loaded from object store")]
    private partial void LogFailedToGetServerDataEncounter(Guid ServerDataObjectId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not generate preview for buildplate")]
    private partial void LogCouldNotGeneratePreviewForBuildplate();

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to store new world data object for buildplate {BuildplateId} in object store")]
    private partial void LogFailedToStoreData(Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to store new preview object for buildplate {BuildplateId} in object store")]
    private partial void LogFailedToStorePreview(Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stored new snapshot for buildplate {BuildplateId}")]
    private partial void LogStoredNewSnapshotForBuildplate(Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping stale save for buildplate {BuildplateId}: save timestamp {SaveTimestamp} is older than current {CurrentLastModified}")]
    private partial void LogSkippingStaleBuildplateSave(Guid BuildplateId, DateTimeOffset SaveTimestamp, DateTimeOffset CurrentLastModified);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error saving world")]
    private partial void LogErrorSavingWorld(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unknown instance type '{Type}' in HandlePlayerConnected")]
    private partial void LogExpectedBackpackContentsInPlayerDisconnectedRequest(BuildplateInstancesManager.InstanceType Type);

    [LoggerMessage(Level = LogLevel.Error, Message = "Expected backpack contents in player disconnected request")]
    private partial void LogExpectedBackpackContentsInPlayerDisconnectedRequest();

    [LoggerMessage(Level = LogLevel.Error, Message = "Backpack contents contained item that is not in item catalog")]
    private partial void LogBackpackContentsContainedItemThatIsNotInItemCatalog();

    [LoggerMessage(Level = LogLevel.Error, Message = "Backpack contents contained non-stackable item without instance ID")]
    private partial void LogBackpackContentsContainedNonStackableItemWithoutInstanceId();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Buildplate instance {InstanceId} attempted to remove item {ItemId} {ItemInstanceOrCount} from player {AccountId} that is not in inventory")]
    private partial void LogBuildplateInstanceAttemptedToRemoveItemFromPlayerThatIsNotInInventory(Guid InstanceId, Guid ItemId, string ItemInstanceOrCount, Guid AccountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Buildplate instance {InstanceId} attempted to update item wear for item {ItemId} {ItemInstanceId} player {AccountId} that is not in inventory")]
    private partial void LogBuildplateInstanceAttemptedToUpdateItemWearForItemPlayerThatIsNotInInventory(Guid InstanceId, Guid ItemId, Guid ItemInstanceId, Guid AccountId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Bad JSON in buildplates event bus request")]
    private static partial void LogBadJsonInBuildplatesEventBusRequest(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Handling buildplates request: {RequestType}")]
    private partial void LogHandlingBuildplatesRequest(string RequestType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Handling playerConnected request. Raw payload: {Payload}")]
    private partial void LogHandlingPlayerConnectedRawPayload(string Payload);

    [LoggerMessage(Level = LogLevel.Debug, Message = "playerConnected request has explicit InstanceId {InstanceId}")]
    private partial void LogPlayerConnectedExplicitInstanceId(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to parse PlayerConnectedRequest from raw payload: {Payload}")]
    private partial void LogFailedToParsePlayerConnectedRequest(string Payload);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not resolve InstanceId for player {PlayerUuid}")]
    private partial void LogCouldNotResolveInstanceIdForPlayer(Guid PlayerUuid);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Resolved InstanceId {InstanceId} for player {PlayerUuid}")]
    private partial void LogResolvedInstanceIdForPlayer(Guid InstanceId, Guid PlayerUuid);

    [LoggerMessage(Level = LogLevel.Warning, Message = "HandlePlayerConnectedAsync returned null for instance {InstanceId}, player {PlayerUuid}")]
    private partial void LogHandlePlayerConnectedReturnedNull(Guid InstanceId, Guid? PlayerUuid);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rejected playerConnected for player {PlayerUuid} on instance {InstanceId}: missing or mismatched join code")]
    private partial void LogPlayerConnectedInvalidJoinCode(Guid InstanceId, Guid PlayerUuid);

    [LoggerMessage(Level = LogLevel.Warning, Message = "HandlePlayerConnectedAsync: GetInstanceInfo({InstanceId}) returned null")]
    private partial void LogPlayerConnectedGetInstanceInfoReturnedNull(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Host player {PlayerId} disconnected from instance {InstanceId}, stopping instance")]
    private partial void LogHostPlayerDisconnectedStoppingInstance(Guid PlayerId, Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to stop instance {InstanceId} after host disconnect")]
    private partial void LogFailedToStopInstanceAfterHostDisconnect(Exception ex, Guid InstanceId);
}
