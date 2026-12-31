using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Solace.Common;
using Solace.Common.Utils;
using Solace.EventBus.Client;

namespace Solace.ApiServer.Utils;

internal sealed partial class BuildplateInstancesManager : IAsyncDisposable
{
    private Subscriber? _subscriber;
    private RequestSender? _requestSender;

    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<BuildplateInstancesManager> _logger;

    private readonly Dictionary<Guid, TaskCompletionSource<bool>?> _pendingInstances = [];
    private readonly Dictionary<Guid, InstanceInfo> _instances = [];
    private readonly Dictionary<Guid, HashSet<Guid>> _instancesByBuildplateId = [];
    private readonly Dictionary<Guid, Guid> _playerToInstance = [];

    public sealed class InstanceStoppedEventArgs(Guid instanceId) : EventArgs
    {
        public Guid InstanceId { get; } = instanceId;
    }

    public event EventHandler<InstanceStoppedEventArgs>? InstanceStopped;
    private readonly Dictionary<string, Guid> _joinCodeToInstance = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly HashSet<Guid> _dirtyEncounters = [];

    public BuildplateInstancesManager(IHostApplicationLifetime lifetime, ILogger<BuildplateInstancesManager> logger)
    {
        _lifetime = lifetime;
        _logger = logger;
    }

    internal async Task InitializeAsync(EventBusClient eventBusClient)
    {
        _subscriber = await eventBusClient.AddSubscriberAsync("buildplates",
            HandleEvent,
            exception =>
            {
                LogBuildplatesEventBusSubscriberError(exception);
                _lifetime.StopApplication();
                return Task.CompletedTask;
            }
        );

        _requestSender = await eventBusClient.AddRequestSenderAsync();
    }

    public async Task<Guid?> RequestBuildplateInstanceAsync(Guid? playerId, Guid? encounterId, Guid buildplateId, Guid? templateId, InstanceType type, DateTimeOffset shutdownTime, bool night, CancellationToken cancellationToken = default)
    {
        if (playerId is null && type is not InstanceType.ENCOUNTER)
        {
#pragma warning disable MA0015 // Specify the parameter name in ArgumentException
            throw new ArgumentException($"{nameof(playerId)} cannot be null when {nameof(type)} is not {nameof(InstanceType.ENCOUNTER)}.");
        }

        if (encounterId is not null && type is not InstanceType.ENCOUNTER and not InstanceType.PLAYER_ADVENTURE)
        {
            throw new ArgumentException($"{nameof(encounterId)} can only be set when {nameof(type)} is {nameof(InstanceType.ENCOUNTER)} or {nameof(InstanceType.PLAYER_ADVENTURE)}.");
#pragma warning restore MA0015 // Specify the parameter name in ArgumentException
        }

        if (playerId is not null && encounterId is not null)
        {
            LogFindingBuildplateInstanceForBuildplateEncounterPlayer(buildplateId, type, encounterId.Value, playerId.Value);
        }
        else if (playerId is not null)
        {
            LogFindingBuildplateInstanceForBuildplatePlayer(buildplateId, type, playerId.Value);
        }
        else if (encounterId is not null)
        {
            LogFindingBuildplateInstanceForBuildplateEncounter(buildplateId, type, encounterId.Value);
        }
        else
        {
            LogFindingBuildplateInstanceForBuildplate(buildplateId, type);
        }

        lock (_instances)
        {
            var instanceIds = _instancesByBuildplateId.GetValueOrDefault(buildplateId);
            if (instanceIds is not null)
            {
                foreach (var loopInstanceId in instanceIds)
                {
                    var instanceInfo = _instances.GetValueOrDefault(loopInstanceId);
                    if (instanceInfo is not null && !instanceInfo.ShuttingDown)
                    {
                        if (instanceInfo.Type == type &&
                            instanceInfo.PlayerId == playerId &&
                            instanceInfo.EncounterId == encounterId
                        )
                        {
                            LogFoundExistingBuildplateInstance(loopInstanceId);
                            return loopInstanceId;
                        }
                    }
                }
            }
        }

        LogStartingNewInstance();

        Debug.Assert(_requestSender is not null);

        var instanceIdString = (await _requestSender.RequestAsync("buildplates", "start", Json.Serialize(new StartRequest(playerId, encounterId, buildplateId, templateId, night, type, shutdownTime)), cancellationToken))?.Value as string;
        if (!Guid.TryParse(instanceIdString, out var instanceId))
        {
            LogBuildplateStartRequestWasRejectedIgnored();
            return null;
        }

        TaskCompletionSource<bool> completableFuture = new();
        lock (_instances)
        {
            if (playerId is not null)
            {
                _playerToInstance[playerId.Value] = instanceId;
                LogMappedPlayerToInstance(playerId.Value, instanceId);
            }

            if (_instances.TryGetValue(instanceId, out var existingInfo) && existingInfo.Ready && existingInfo.Port > 0)
            {
                completableFuture.SetResult(true);
            }
            else
            {
                lock (_pendingInstances)
                {
                    _pendingInstances[instanceId] = completableFuture;
                }
            }
        }

        bool started;
        try
        {
            started = await completableFuture.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
        catch (TimeoutException)
        {
            lock (_pendingInstances)
            {
                _pendingInstances.Remove(instanceId);
            }

            LogCouldNotStartBuildplateInstance(instanceId);
            return null;
        }

        if (!started)
        {
            LogCouldNotStartBuildplateInstance(instanceId);
            return null;
        }

        return instanceId;
    }

    public InstanceInfo? FindInstanceByJoinCode(string joinCode)
    {
        if (string.IsNullOrWhiteSpace(joinCode))
        {
            return null;
        }

        lock (_instances)
        {
            if (_joinCodeToInstance.TryGetValue(joinCode.Trim(), out var instanceId)
                && _instances.TryGetValue(instanceId, out var info)
                && !info.ShuttingDown)
            {
                return info;
            }

            return null;
        }
    }

    public InstanceInfo? FindInstanceByEncounterId(Guid encounterId)
    {
        lock (_instances)
        {
            foreach (var info in _instances.Values)
            {
                if (!info.ShuttingDown && info.EncounterId == encounterId)
                {
                    return info;
                }
            }

            return null;
        }
    }

    public InstanceInfo? GetInstanceInfo(Guid instanceId)
    {
        lock (_instances)
        {
            return _instances.GetValueOrDefault(instanceId);
        }
    }

    public void MapPlayerToInstance(Guid playerId, Guid instanceId)
    {
        lock (_instances)
        {
            _playerToInstance[playerId] = instanceId;
            LogMappedPlayerToInstance(playerId, instanceId);
        }
    }

    public void MarkEncounterDirty(Guid encounterId)
    {
        lock (_instances)
        {
            _dirtyEncounters.Add(encounterId);
        }
    }

    public bool IsEncounterDirty(Guid encounterId)
    {
        lock (_instances)
        {
            return _dirtyEncounters.Contains(encounterId);
        }
    }

    public Guid? GetInstanceIdForPlayer(Guid playerId)
    {
        lock (_instances)
        {
            if (_playerToInstance.TryGetValue(playerId, out var instanceId))
            {
                return instanceId;
            }

            LogPlayerNotFoundInInstanceMap(playerId, _playerToInstance.Count, string.Join(", ", _playerToInstance.Select(kv => $"{kv.Key} => {kv.Value}")));
            return null;
        }
    }

    public InstanceInfo? GetInstanceInfoForPlayer(Guid playerId)
    {
        lock (_instances)
        {
            var instanceId = _playerToInstance.GetValueOrDefault(playerId);
            return instanceId != default ? _instances.GetValueOrDefault(instanceId) : null;
        }
    }

    public async Task<string?> GetBuildplatePreviewAsync(byte[] serverData, bool night, CancellationToken cancellationToken = default)
    {
        LogRequestingBuildplatePreview();

        Debug.Assert(_requestSender is not null);

        var preview = (await _requestSender.RequestAsync("buildplates", "preview", Json.Serialize(new PreviewRequest(Convert.ToBase64String(serverData), night)), cancellationToken))?.Value as string;
        if (preview is null)
        {
            LogPreviewRequestWasRejectedIgnored();
        }

        return preview;
    }

    public async Task<bool> StopInstanceAsync(Guid instanceId, CancellationToken cancellationToken = default)
    {
        LogStoppingBuildplateInstance(instanceId);

        if (_requestSender is null)
        {
            return false;
        }

        var response = await _requestSender.RequestAsync("buildplates", "stop", instanceId.ToString(), cancellationToken);
        return response is not null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_subscriber is not null)
        {
            await _subscriber.DisposeAsync();
        }

        if (_requestSender is not null)
        {
            await _requestSender.DisposeAsync();
        }
    }

    private async Task HandleEvent(SubscriberEvent @event, CancellationToken cancellationToken)
    {
        var eventData = (string)@event.Data.Value!;

        switch (@event.Type)
        {
            case "started":
                {
                    StartNotification startNotification;
                    try
                    {
                        startNotification = Json.Deserialize<StartNotification>(eventData)!;
                        if (startNotification.PlayerId is null && startNotification.Type is not InstanceType.ENCOUNTER)
                        {
                            // Log.Warning("Bad start notification");
                            return;
                        }

                        bool isReady;
                        lock (_instances)
                        {
                            LogBuildplateInstanceHasStarted(startNotification.InstanceId);
                            isReady = _instances.TryGetValue(startNotification.InstanceId, out var existingInfo) && existingInfo.Ready;
                            var isShuttingDown = existingInfo?.ShuttingDown ?? false;
                            var joinCode = existingInfo?.PlayerJoinCode;
                            if (joinCode is null)
                            {
                                do
                                {
                                    joinCode = GenerateJoinCode();
                                }
                                while (_joinCodeToInstance.ContainsKey(joinCode));
                            }

                            _instances[startNotification.InstanceId] = new InstanceInfo(
                                startNotification.Type,
                                startNotification.InstanceId,
                                startNotification.PlayerId,
                                startNotification.EncounterId,
                                startNotification.BuildplateId,
                                startNotification.TemplateId,
                                startNotification.Address,
                                startNotification.Port,
                                isReady,
                                isShuttingDown,
                                joinCode
                            );

                            _joinCodeToInstance[joinCode] = startNotification.InstanceId;

                            _instancesByBuildplateId.ComputeIfAbsent(startNotification.BuildplateId, buildplateId => [])!.Add(startNotification.InstanceId);
                            if (startNotification.PlayerId is not null)
                            {
                                _playerToInstance[startNotification.PlayerId.Value] = startNotification.InstanceId;
                            }

                            LogHandledStartedEvent(startNotification.InstanceId, startNotification.PlayerId, startNotification.Type, startNotification.Address, startNotification.Port, isReady);
                        }

                        lock (_pendingInstances)
                        {
                            if (isReady && _pendingInstances.Remove(startNotification.InstanceId, out var completableFuture) && completableFuture is not null)
                            {
                                completableFuture.SetResult(true);
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        LogBadStartNotification(exception);
                    }
                }

                break;
            case "ready":
                {
                    if (!Guid.TryParse(eventData, out var instanceId))
                    {
                        // Log.Warning($"Failed to parse instance guid for 'ready': '{@event.Data}'");
                        break;
                    }

                    lock (_instances)
                    {
                        var instanceInfo = _instances.GetValueOrDefault(instanceId);
                        LogBuildplateInstanceIsReady(instanceId);
                        if (instanceInfo is not null)
                        {
                            _instances[instanceId] = instanceInfo with { Ready = true, };
                        }
                        else
                        {
                            _instances[instanceId] = new InstanceInfo(
                                default,
                                instanceId,
                                null,
                                null,
                                default,
                                null,
                                "",
                                0,
                                true,
                                false
                            );
                        }
                    }

                    lock (_pendingInstances)
                    {
                        if (_instances.TryGetValue(instanceId, out var info) && info.Port > 0 && _pendingInstances.Remove(instanceId, out var completableFuture))
                        {
                            completableFuture?.SetResult(true);
                        }
                    }
                }

                break;
            case "shuttingDown":
                {
                    if (!Guid.TryParse(eventData, out var instanceId))
                    {
                        // Log.Warning($"Failed to parse instance guid for 'shuttingDown': '{@event.Data}'");
                        break;
                    }

                    lock (_instances)
                    {
                        var instanceInfo = _instances.GetValueOrDefault(instanceId);
                        if (instanceInfo is not null)
                        {
                            LogBuildplateInstanceIsShuttingDown(instanceId);
                            _instances[instanceId] = new InstanceInfo(
                                instanceInfo.Type,
                                instanceInfo.InstanceId,
                                instanceInfo.PlayerId,
                                instanceInfo.EncounterId,
                                instanceInfo.BuildplateId,
                                instanceInfo.TemplateId,
                                instanceInfo.Address,
                                instanceInfo.Port,
                                instanceInfo.Ready,
                                true,
                                instanceInfo.PlayerJoinCode
                            );
                        }
                    }
                }

                break;
            case "stopped":
                {
                    if (!Guid.TryParse(eventData, out var instanceId))
                    {
                        // Log.Warning($"Failed to parse instance guid for 'stopped': '{@event.Data}'");
                        break;
                    }

                    lock (_instances)
                    {
                        if (_instances.Remove(instanceId, out var instanceInfo))
                        {
                            LogBuildplateInstancHasStopped(instanceId);

                            var instanceIds = _instancesByBuildplateId.GetValueOrDefault(instanceInfo.BuildplateId);
                            instanceIds?.Remove(instanceInfo.InstanceId);
                            if (instanceInfo.PlayerJoinCode is not null)
                            {
                                _joinCodeToInstance.Remove(instanceInfo.PlayerJoinCode);
                            }

                            var stalePlayers = _playerToInstance
                                .Where(item => item.Value == instanceId)
                                .Select(item => item.Key)
                                .ToList();
                            foreach (var stalePlayerId in stalePlayers)
                            {
                                _playerToInstance.Remove(stalePlayerId);
                            }
                        }
                    }

                    InstanceStopped?.Invoke(this, new InstanceStoppedEventArgs(instanceId));
                }

                break;
            default:
                break;
        }
    }

    private sealed record StartRequest(
        Guid? PlayerId,
        Guid? EncounterId,
        Guid BuildplateId,
        Guid? TemplateId,
        bool Night,
        InstanceType Type,
        DateTimeOffset ShutdownTime
    );

    private sealed record PreviewRequest(
        string ServerDataBase64,
        bool Night
    );

    private sealed record StartNotification(
        Guid InstanceId,
        Guid? PlayerId,
        Guid? EncounterId,
        Guid BuildplateId,
        Guid? TemplateId,
        string Address,
        int Port,
        InstanceType Type
    );

    [JsonConverter(typeof(JsonStringEnumConverter<InstanceType>))]
    internal enum InstanceType
    {
#pragma warning disable CA1707 // Identifiers should not contain underscores
        BUILD,
        PLAY,
        SHARED_BUILD,
        SHARED_PLAY,
        ENCOUNTER,
        PLAYER_ADVENTURE,
#pragma warning restore CA1707 // Identifiers should not contain underscores
    }

    internal sealed record InstanceInfo(
        InstanceType Type,

        Guid InstanceId,

        Guid? PlayerId,
        Guid? EncounterId,
        Guid BuildplateId,
        Guid? TemplateId,

        string Address,
        int Port,

        bool Ready,
        bool ShuttingDown,
        string? PlayerJoinCode = null
    );

    private static string GenerateJoinCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return RandomNumberGenerator.GetString(alphabet, 8);
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Buildplates event bus subscriber error")]
    private partial void LogBuildplatesEventBusSubscriberError(Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Finding buildplate instance for buildplate {BuildplateId} type {Type} encounter {EncounterId} player {AccountId}")]
    private partial void LogFindingBuildplateInstanceForBuildplateEncounterPlayer(Guid BuildplateId, InstanceType Type, Guid EncounterId, Guid AccountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Finding buildplate instance for buildplate {BuildplateId} type {Type} player {AccountId}")]
    private partial void LogFindingBuildplateInstanceForBuildplatePlayer(Guid BuildplateId, InstanceType Type, Guid AccountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Finding buildplate instance for buildplate {BuildplateId} type {Type} encounter {EncounterId}")]
    private partial void LogFindingBuildplateInstanceForBuildplateEncounter(Guid BuildplateId, InstanceType Type, Guid EncounterId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Finding buildplate instance for buildplate {BuildplateId} type {Type}")]
    private partial void LogFindingBuildplateInstanceForBuildplate(Guid BuildplateId, InstanceType Type);

    [LoggerMessage(Level = LogLevel.Information, Message = "Found existing buildplate instance {InstanceId}")]
    private partial void LogFoundExistingBuildplateInstance(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Did not find existing instance, starting new instance")]
    private partial void LogStartingNewInstance();

    [LoggerMessage(Level = LogLevel.Error, Message = "Buildplate start request was rejected/ignored")]
    private partial void LogBuildplateStartRequestWasRejectedIgnored();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not start buildplate instance {InstanceId}")]
    private partial void LogCouldNotStartBuildplateInstance(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Requesting buildplate preview")]
    private partial void LogRequestingBuildplatePreview();

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview request was rejected/ignored")]
    private partial void LogPreviewRequestWasRejectedIgnored();

    [LoggerMessage(Level = LogLevel.Information, Message = "Buildplate instance {InstanceId} has started")]
    private partial void LogBuildplateInstanceHasStarted(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Bad start notification")]
    private partial void LogBadStartNotification(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Buildplate instance {InstanceId} is ready")]
    private partial void LogBuildplateInstanceIsReady(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Buildplate instance {InstanceId} is shutting down")]
    private partial void LogBuildplateInstanceIsShuttingDown(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Buildplate instance {InstanceId} has stopped")]
    private partial void LogBuildplateInstancHasStopped(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopping buildplate instance {InstanceId}")]
    private partial void LogStoppingBuildplateInstance(Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Mapped player {PlayerId} to instance {InstanceId} on start request")]
    private partial void LogMappedPlayerToInstance(Guid PlayerId, Guid InstanceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GetInstanceIdForPlayer: player {PlayerId} not found in _playerToInstance. Current mappings ({Count}): {Mappings}")]
    private partial void LogPlayerNotFoundInInstanceMap(Guid PlayerId, int Count, string Mappings);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Handled 'started' event for instance {InstanceId}: playerId={PlayerId}, type={Type}, address={Address}:{Port}, isReady={IsReady}")]
    private partial void LogHandledStartedEvent(Guid InstanceId, Guid? PlayerId, InstanceType Type, string Address, int Port, bool IsReady);
}
