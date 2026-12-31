using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Solace.Buildplate.Model;
using Solace.Common.Utils;
using Solace.EventBus.Client;

namespace Solace.ApiServer.Utils;

internal sealed partial class TappablesManager : IAsyncDisposable
{
    public const int BASE_TAPPABLE_INTERACTION_RADIUS_METERS = 70;
    public const double TAPPABLE_INTERACTION_RADIUS_MARGIN_METERS = 5.0;
    internal static readonly TimeSpan GRACE_PERIOD = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TILE_NOTIFICATION_THROTTLE = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TILE_NOTIFICATION_RETENTION = TimeSpan.FromMinutes(2);

    private Subscriber? _subscriber;
    private RequestSender? _requestSender;

    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly IHostApplicationLifetime _lifetime;

    private readonly ConcurrentDictionary<(int X, int Y), ConcurrentDictionary<Guid, (Tappable Item, double MapX, double MapY)>> _tappables = [];
    private readonly ConcurrentDictionary<(int X, int Y), ConcurrentDictionary<Guid, (Encounter Item, double MapX, double MapY)>> _encounters = [];
    private readonly ConcurrentDictionary<(Guid AccountId, int TileX, int TileY), DateTimeOffset> _lastTileNotification = [];
    private int _pruneCounter;

    public TappablesManager(ILogger<TappablesManager> logger, TimeProvider timeProvider, IHostApplicationLifetime lifetime)
    {
        _logger = logger;
        _timeProvider = timeProvider;
        _lifetime = lifetime;
    }

    internal async Task InitializeAsync(EventBusClient eventBusClient)
    {
        _subscriber = await eventBusClient.AddSubscriberAsync("tappables",
            HandleEvent,
            exception =>
            {
                LogTappablesEventBusSubscriberError(exception);
                _lifetime.StopApplication();
                return Task.CompletedTask;
            });
        _requestSender = await eventBusClient.AddRequestSenderAsync();
    }

    public List<Tappable> GetTappablesAround(double lat, double lon, double radius)
    {
        var centerX = LonToX(lon) * (1 << 16);
        var centerY = LatToY(lat) * (1 << 16);
        var tileX = (int)double.Floor(centerX);
        var tileY = (int)double.Floor(centerY);
        var tileRadius = (int)double.Ceiling(radius);
        var radiusSquared = radius * radius;

        List<Tappable> results = [];
        for (var x = tileX - tileRadius; x <= tileX + tileRadius; x++)
        {
            for (var y = tileY - tileRadius; y <= tileY + tileRadius; y++)
            {
                if (!_tappables.TryGetValue((x, y), out var tileTappables))
                {
                    continue;
                }

                foreach (var (_, entry) in tileTappables)
                {
                    var dx = entry.MapX - centerX;
                    var dy = entry.MapY - centerY;
                    if (dx * dx + dy * dy <= radiusSquared)
                    {
                        results.Add(entry.Item);
                    }
                }
            }
        }

        return results;
    }

    public List<Encounter> GetEncountersAround(double lat, double lon, double radius)
    {
        var centerX = LonToX(lon) * (1 << 16);
        var centerY = LatToY(lat) * (1 << 16);
        var tileX = (int)double.Floor(centerX);
        var tileY = (int)double.Floor(centerY);
        var tileRadius = (int)double.Ceiling(radius);
        var radiusSquared = radius * radius;

        List<Encounter> results = [];
        for (var x = tileX - tileRadius; x <= tileX + tileRadius; x++)
        {
            for (var y = tileY - tileRadius; y <= tileY + tileRadius; y++)
            {
                if (!_encounters.TryGetValue((x, y), out var tileEncounters))
                {
                    continue;
                }

                foreach (var (_, entry) in tileEncounters)
                {
                    var dx = entry.MapX - centerX;
                    var dy = entry.MapY - centerY;
                    if (dx * dx + dy * dy <= radiusSquared)
                    {
                        results.Add(entry.Item);
                    }
                }
            }
        }

        return results;
    }

    public List<Encounter> GetEncountersAround(float lat, float lon, float radius)
        => GetEncountersAround((double)lat, (double)lon, (double)radius);

    public Tappable? GetTappableWithId(Guid id, (int X, int Y) tileId)
    {
        if (_tappables.TryGetValue(tileId, out var tappablesInTile) && tappablesInTile.TryGetValue(id, out var entry))
        {
            return entry.Item;
        }

        return null;
    }

    public Encounter? GetEncounterWithId(Guid id, (int X, int Y) tileId)
    {
        if (_encounters.TryGetValue(tileId, out var encountersInTile) && encountersInTile.TryGetValue(id, out var entry))
        {
            return entry.Item;
        }

        return null;
    }

    public static bool IsTappableValidFor(Tappable tappable, DateTimeOffset requestTime, float lat, float lon, int extraRadiusMeters = 0)
    {
        if (tappable.SpawnTime - GRACE_PERIOD > requestTime || tappable.SpawnTime + tappable.ValidFor + GRACE_PERIOD <= requestTime)
        {
            return false;
        }

        if (!float.IsFinite(lat) || !float.IsFinite(lon) || lat < -90f || lat > 90f || lon < -180f || lon > 180f)
        {
            return false;
        }

        var maxDistanceMeters = BASE_TAPPABLE_INTERACTION_RADIUS_METERS + int.Max(0, extraRadiusMeters) + TAPPABLE_INTERACTION_RADIUS_MARGIN_METERS;
        return CalculateDistanceMeters(tappable.Lat, tappable.Lon, lat, lon) <= maxDistanceMeters;
    }

    public static double CalculateDistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double earthRadiusMeters = 6_371_000.0;
        var dLat = double.DegreesToRadians(lat2 - lat1);
        var dLon = double.DegreesToRadians(lon2 - lon1);
        var lat1Rad = double.DegreesToRadians(lat1);
        var lat2Rad = double.DegreesToRadians(lat2);

        var sinHalfDLat = double.Sin(dLat / 2.0);
        var sinHalfDLon = double.Sin(dLon / 2.0);
        var a = sinHalfDLat * sinHalfDLat + double.Cos(lat1Rad) * double.Cos(lat2Rad) * sinHalfDLon * sinHalfDLon;
        var c = 2.0 * double.Atan2(double.Sqrt(a), double.Sqrt(double.Max(0.0, 1.0 - a)));
        return earthRadiusMeters * c;
    }

    public static bool IsEncounterValidFor(Encounter encounter, DateTimeOffset requestTime, float? latitude, float? longitude, int extraRadiusMeters = 0)
    {
        if (encounter.SpawnTime - GRACE_PERIOD > requestTime || encounter.SpawnTime + encounter.ValidFor <= requestTime) // no grace period when checking end time because the buildplate instance shutdown does not include the grace period anyway
        {
            return false;
        }

        if (latitude is { } playerLatitude && longitude is { } playerLongitude)
        {
            if (!float.IsFinite(playerLatitude) || !float.IsFinite(playerLongitude) || playerLatitude < -90f || playerLatitude > 90f || playerLongitude < -180f || playerLongitude > 180f)
            {
                return false;
            }

            var maxDistanceMeters = BASE_TAPPABLE_INTERACTION_RADIUS_METERS + int.Max(0, extraRadiusMeters) + TAPPABLE_INTERACTION_RADIUS_MARGIN_METERS;
            return CalculateDistanceMeters(encounter.Lat, encounter.Lon, playerLatitude, playerLongitude) <= maxDistanceMeters;
        }

        return true;
    }

    public async Task NotifyTileActiveAsync(Guid accountId, double lat, double lon, CancellationToken cancellationToken = default)
    {
        Debug.Assert(_requestSender is not null);

        var tileX = XToTile(LonToX(lon));
        var tileY = YToTile(LatToY(lat));
        var now = _timeProvider.GetUtcNow();
        var notificationKey = (accountId, tileX, tileY);

        if (_lastTileNotification.TryGetValue(notificationKey, out var lastNotified)
            && now - lastNotified < TILE_NOTIFICATION_THROTTLE)
        {
            return;
        }

        var response = await _requestSender.RequestAsync(
            "tappables",
            "activeTile",
            JsonSerializer.Serialize(new ActiveTileNotification(tileX, tileY, accountId.ToString()), AppJsonContext.Default.ActiveTileNotification),
            cancellationToken);
        if (response is null)
        {
            LogActiveTileNotificationEventWasRejectedIgnored();
            return;
        }

        _lastTileNotification[notificationKey] = now;

        if (response.Value.Value is string responseJson && !string.IsNullOrEmpty(responseJson))
        {
            try
            {
                var activeTileResponse = JsonSerializer.Deserialize(responseJson, AppJsonContext.Default.ActiveTileResponse);
                if (activeTileResponse is not null)
                {
                    foreach (var tappable in activeTileResponse.Tappables)
                    {
                        AddTappable(tappable);
                    }

                    foreach (var encounter in activeTileResponse.Encounters)
                    {
                        AddEncounter(encounter);
                    }
                }
            }
            catch (Exception exception)
            {
                LogFailedToDeserialiseActiveTileResponse(exception);
            }
        }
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

    internal sealed record ActiveTileNotification(
        int X,
        int Y,
        string PlayerId
    );

    private Task HandleEvent(SubscriberEvent @event, CancellationToken cancellationToken)
    {
        var eventData = (string)@event.Data.Value!;

        switch (@event.Type)
        {
            case "tappableSpawn":
                {
                    Tappable[]? tappables;
                    try
                    {
                        tappables = JsonSerializer.Deserialize(eventData, AppJsonContext.Default.TappableArray);
                    }
                    catch (Exception exception)
                    {
                        LogFailedToDeserialiseTappableSpawnEvent(exception);
                        break;
                    }

                    Debug.Assert(tappables is not null);

                    foreach (var tappable in tappables)
                    {
                        AddTappable(tappable);
                    }

                    if (_pruneCounter++ == 10)
                    {
                        _pruneCounter = 0;
                        Prune(@event.Timestamp);
                    }
                }

                break;
            case "encounterSpawn":
                {
                    Encounter[]? encounters;

                    try
                    {
                        encounters = JsonSerializer.Deserialize(eventData, AppJsonContext.Default.EncounterArray);
                    }
                    catch (Exception exception)
                    {
                        LogFailedToDeserialiseEncounterSpawnEvent(exception);
                        break;
                    }

                    Debug.Assert(encounters is not null);

                    foreach (var encounter in encounters)
                    {
                        AddEncounter(encounter);
                    }

                    if (_pruneCounter++ == 10)
                    {
                        _pruneCounter = 0;
                        Prune(@event.Timestamp);
                    }
                }

                break;
        }

        return Task.CompletedTask;
    }

    private void AddTappable(Tappable tappable)
    {
        var mapX = LonToX(tappable.Lon) * (1 << 16);
        var mapY = LatToY(tappable.Lat) * (1 << 16);
        var tileId = ((int)double.Floor(mapX), (int)double.Floor(mapY));
        _tappables.GetOrAdd(tileId, static _ => [])[tappable.Id] = (tappable, mapX, mapY);
    }

    private void AddEncounter(Encounter encounter)
    {
        var mapX = LonToX(encounter.Lon) * (1 << 16);
        var mapY = LatToY(encounter.Lat) * (1 << 16);
        var tileId = ((int)double.Floor(mapX), (int)double.Floor(mapY));
        _encounters.GetOrAdd(tileId, static _ => [])[encounter.Id] = (encounter, mapX, mapY);
    }

    private void Prune(DateTimeOffset currentTime)
    {
        foreach (var (_, tileTappables) in _tappables)
        {
            tileTappables.RemoveAll(entry =>
            {
                var tappable = entry.Value.Item;
                var expiresAt = tappable.SpawnTime + tappable.ValidFor;
                return expiresAt + GRACE_PERIOD <= currentTime;
            });
        }

        _tappables.RemoveAll(entry => entry.Value.IsEmpty);

        foreach (var (_, tileEncounters) in _encounters)
        {
            tileEncounters.RemoveAll(entry =>
            {
                var encounter = entry.Value.Item;
                var expiresAt = encounter.SpawnTime + encounter.ValidFor;
                return expiresAt + GRACE_PERIOD <= currentTime;
            });
        }

        _encounters.RemoveAll(entry => entry.Value.IsEmpty);
        _lastTileNotification.RemoveAll(entry => currentTime - entry.Value >= TILE_NOTIFICATION_RETENTION);
    }

    public static (int X, int Y) LocationToTileId(float lat, float lon)
        => (XToTile(LonToX(lon)), YToTile(LatToY(lat)));

    public static string LocationToTileIdString(float lat, float lon)
    {
        var (x, y) = LocationToTileId(lat, lon);
        return $"{x}_{y}";
    }

    public static bool TryParseTileId(ReadOnlySpan<char> tileIdStr, out (int X, int Y) tileId)
    {
        var underscoreIndex = tileIdStr.IndexOf('_');

        if (underscoreIndex is -1)
        {
            Unsafe.SkipInit(out tileId);
            return false;
        }

        if (!int.TryParse(tileIdStr[..underscoreIndex], CultureInfo.InvariantCulture, out var x))
        {
            Unsafe.SkipInit(out tileId);
            return false;
        }

        if (!int.TryParse(tileIdStr[(underscoreIndex + 1)..], CultureInfo.InvariantCulture, out var y))
        {
            Unsafe.SkipInit(out tileId);
            return false;
        }

        tileId = (x, y);
        return true;
    }

    private static double LonToX(double lon)
        => (1.0 + double.DegreesToRadians(lon) / double.Pi) / 2.0;

    private static double LatToY(double lat)
        => (1.0 - double.Log(double.Tan(double.DegreesToRadians(lat)) + 1.0 / double.Cos(double.DegreesToRadians(lat))) / double.Pi) / 2.0;

    private static int XToTile(double x)
        => (int)double.Floor(x * (1 << 16));

    private static int YToTile(double y)
        => (int)double.Floor(y * (1 << 16));

    internal sealed record Tappable(
        Guid Id,
        float Lat,
        float Lon,
        DateTimeOffset SpawnTime,
        TimeSpan ValidFor,
        string Icon,
        Tappable.RarityE Rarity,
        Tappable.Item[] Items
    )
    {
        [JsonConverter(typeof(JsonStringEnumConverter<RarityE>))]
        internal enum RarityE
        {
            COMMON,
            UNCOMMON,
            RARE,
            EPIC,
            LEGENDARY,
        }

        internal sealed record Item(
            Guid Id,
            int Count
        );
    }

    internal sealed record Encounter(
        Guid Id,
        float Lat,
        float Lon,
        DateTimeOffset SpawnTime,
        TimeSpan ValidFor,
        string Icon,
        Encounter.RarityE Rarity,
        Guid EncounterBuildplateId,
        AdventureEncounterType EncounterType = AdventureEncounterType.SHORT_8X8_HOSTILE
    )
    {
        [JsonConverter(typeof(JsonStringEnumConverter<RarityE>))]
        internal enum RarityE
        {
            COMMON,
            UNCOMMON,
            RARE,
            EPIC,
            LEGENDARY,
        }
    }

    internal sealed record ActiveTileResponse(
        List<Tappable> Tappables,
        List<Encounter> Encounters
    );

    [LoggerMessage(Level = LogLevel.Critical, Message = "Tappables event bus subscriber error")]
    private partial void LogTappablesEventBusSubscriberError(Exception? exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Active tile notification event was rejected/ignored")]
    private partial void LogActiveTileNotificationEventWasRejectedIgnored();

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to deserialise active tile response")]
    private partial void LogFailedToDeserialiseActiveTileResponse(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to deserialise tappable spawn event")]
    private partial void LogFailedToDeserialiseTappableSpawnEvent(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to deserialise encounter spawn event")]
    private partial void LogFailedToDeserialiseEncounterSpawnEvent(Exception exception);
}
