using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Solace.Buildplate.Model;
using Solace.Common;
using Solace.Common.Utils;
using Solace.EventBus.Client;

namespace Solace.ApiServer.Utils;

internal sealed partial class TappablesManager : IAsyncDisposable
{
    public const int BASE_TAPPABLE_INTERACTION_RADIUS_METERS = 70;
    public const double TAPPABLE_INTERACTION_RADIUS_MARGIN_METERS = 5.0;
    private static readonly TimeSpan GRACE_PERIOD = TimeSpan.FromSeconds(5);

    private Subscriber? _subscriber;
    private RequestSender? _requestSender;

    private readonly ILogger _logger;

    private readonly ConcurrentDictionary<(int X, int Y), ConcurrentDictionary<Guid, Tappable>> _tappables = [];
    private readonly ConcurrentDictionary<(int X, int Y), ConcurrentDictionary<Guid, Encounter>> _encounters = [];
    private int _pruneCounter;

    public TappablesManager(ILogger<TappablesManager> logger)
    {
        _logger = logger;
    }

    internal async Task InitializeAsync(EventBusClient eventBusClient)
    {
        _subscriber = await eventBusClient.AddSubscriberAsync("tappables",
            HandleEvent,
            async exception =>
            {
                LogTappablesEventBusSubscriberError(exception);
                Console.Error.WriteLine(exception);
                Console.Error.Flush();
                Environment.Exit(1);
            });
        _requestSender = await eventBusClient.AddRequestSenderAsync();
    }

    public Tappable[] GetTappablesAround(double lat, double lon, double radius)
        => [.. GetTileIdsAround(lat, lon, radius)
            .Select(tileId => _tappables.GetValueOrDefault(tileId))
            .Where(tappables => tappables is not null)
            .Select(items => items!.Values)
            .SelectMany(stream => stream)
            .Where(tappable =>
            {
                var dx = LonToX(tappable.Lon) * (1 << 16) - LonToX(lon) * (1 << 16);
                var dy = LatToY(tappable.Lat) * (1 << 16) - LatToY(lat) * (1 << 16);
                var distanceSquared = dx * dx + dy * dy;
                return distanceSquared <= radius * radius;
            })];

    public Encounter[] GetEncountersAround(double lat, double lon, double radius)
        => [.. GetTileIdsAround(lat, lon, radius)
            .Select(tileId => _encounters.GetValueOrDefault(tileId))
            .Where(encounters => encounters is not null)
            .SelectMany(encounters => encounters!.Values)
            .Where(encounter =>
            {
                var dx = LonToX(encounter.Lon) * (1 << 16) - LonToX(lon) * (1 << 16);
                var dy = LatToY(encounter.Lat) * (1 << 16) - LatToY(lat) * (1 << 16);
                var distanceSquared = dx * dx + dy * dy;
                return distanceSquared <= radius * radius;
            })];

    public Encounter[] GetEncountersAround(float lat, float lon, float radius)
        => [.. GetTileIdsAround(lat, lon, radius)
            .Select(tileId => _encounters.GetValueOrDefault(tileId))
            .Where(encounters => encounters is not null)
            .Select(encounters => encounters!.Values)
            .SelectMany(encounters => encounters)
            .Where(encounter =>
            {
                var dx = LonToX(encounter.Lon) * (1 << 16) - LonToX(lon) * (1 << 16);
                var dy = LatToY(encounter.Lat) * (1 << 16) - LatToY(lat) * (1 << 16);
                var distanceSquared = dx * dx + dy * dy;
                return distanceSquared <= radius * radius;
            })];

    private static IEnumerable<(int X, int Y)> GetTileIdsAround(double lat, double lon, double radius)
    {
        var tileX = XToTile(LonToX(lon));
        var tileY = YToTile(LatToY(lat));
        var tileRadius = (int)double.Ceiling(radius);
        var sideLength = (tileRadius * 2) + 1;

        return Enumerable.Range(tileX - tileRadius, sideLength).Select(x => Enumerable.Range(tileY - tileRadius, sideLength).Select(y => (x, y))).SelectMany(stream => stream);
    }

    public Tappable? GetTappableWithId(Guid id, (int X, int Y) tileId)
    {
        var tappablesInTile = _tappables.GetValueOrDefault(tileId);
        if (tappablesInTile is not null)
        {
            var tappable = tappablesInTile.GetValueOrDefault(id);
            if (tappable is not null)
            {
                return tappable;
            }
        }

        return null;
    }

    public Encounter? GetEncounterWithId(Guid id, (int X, int Y) tileId)
    {
        var encountersInTile = _encounters.GetValueOrDefault(tileId);
        if (encountersInTile is not null)
        {
            var encounter = encountersInTile.GetValueOrDefault(id);
            if (encounter is not null)
            {
                return encounter;
            }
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

    // TODO: actually use this
#pragma warning disable IDE0060 // Remove unused parameter
#pragma warning disable CA1822 // Mark members as static
    public bool IsEncounterValidFor(Encounter encounter, DateTimeOffset requestTime, float lat, float lon)
#pragma warning restore CA1822 // Mark members as static
#pragma warning restore IDE0060 // Remove unused parameter
    {
        if (encounter.SpawnTime - GRACE_PERIOD > requestTime || encounter.SpawnTime + encounter.ValidFor <= requestTime) // no grace period when checking end time because the buildplate instance shutdown does not include the grace period anyway
        {
            return false;
        }

        // TODO: check player location is in radius, account for boosts

        return true;
    }

    public async Task NotifyTileActiveAsync(Guid accountId, double lat, double lon, CancellationToken cancellationToken = default)
    {
        Debug.Assert(_requestSender is not null);

        var tileX = XToTile(LonToX(lon));
        var tileY = YToTile(LatToY(lat));
        var response = await _requestSender.RequestAsync("tappables", "activeTile", Json.Serialize(new ActiveTileNotification(tileX, tileY, accountId.ToString())), cancellationToken);
        if (response is null)
        {
            LogActiveTileNotificationEventWasRejectedIgnored();
            return;
        }

        if (response.Value.Value is string responseJson && !string.IsNullOrEmpty(responseJson))
        {
            try
            {
                var activeTileResponse = Json.Deserialize<ActiveTileResponse>(responseJson);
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

    private sealed record ActiveTileNotification(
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
                        tappables = Json.Deserialize<Tappable[]>(eventData);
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
                        encounters = Json.Deserialize<Encounter[]>(eventData);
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
        var tileId = LocationToTileId(tappable.Lat, tappable.Lon);
        _tappables.GetOrAdd(tileId, static _ => [])[tappable.Id] = tappable;
    }

    private void AddEncounter(Encounter encounter)
    {
        var tileId = LocationToTileId(encounter.Lat, encounter.Lon);
        _encounters.GetOrAdd(tileId, static _ => [])[encounter.Id] = encounter;
    }

    private void Prune(DateTimeOffset currentTime)
    {
        foreach (var tileTappables in _tappables.Values)
        {
            tileTappables.RemoveAll(entry =>
            {
                var tappable = entry.Value;
                var expiresAt = tappable.SpawnTime + tappable.ValidFor;
                return expiresAt + GRACE_PERIOD <= currentTime;
            });
        }

        _tappables.RemoveAll(entry => entry.Value.IsEmpty);

        foreach (var tileEncounters in _encounters.Values)
        {
            tileEncounters.RemoveAll(entry =>
            {
                var encounter = entry.Value;
                var expiresAt = encounter.SpawnTime + encounter.ValidFor;
                return expiresAt + GRACE_PERIOD <= currentTime;
            });
        }

        _encounters.RemoveAll(entry => entry.Value.IsEmpty);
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

    private sealed record ActiveTileResponse(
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
