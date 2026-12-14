using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Player;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    [Test]
    public async Task Tappables_GetLocations_SpawnsAndReturnsActiveLocations(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        JsonArray? activeLocations = null;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var response = await client.GetAsync("/1/api/v1.1/locations/50.0/14.0", cancellationToken);
            await Assert.That(response).IsOk();

            var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            await Assert.That(json).IsNotNull();

            var result = (json!["result"] ?? json["Result"]) as JsonObject;
            await Assert.That(result).IsNotNull();

            activeLocations = (result!["activeLocations"] ?? result["ActiveLocations"]) as JsonArray;
            await Assert.That(activeLocations).IsNotNull();

            if (activeLocations!.Count > 0)
            {
                break;
            }

            await Task.Delay(100, cancellationToken);
        }

        await Assert.That(activeLocations!.Count).IsGreaterThan(0);

        var firstLocation = activeLocations[0] as JsonObject;
        await Assert.That(firstLocation).IsNotNull();

        var id = (firstLocation!["id"] ?? firstLocation["Id"])?.GetValue<string>();
        await Assert.That(id).IsNotNull();

        var locationType = (firstLocation["type"] ?? firstLocation["Type"])?.GetValue<string>();
        await Assert.That(locationType).IsNotNull();
    }

    [Test, NotInParallel("profile_rubies")]
    public async Task Tappables_Redeem_ValidTappable_GivesRewardsAndPreventsDoubleRedeem(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        JsonObject? tappableToRedeem = null;
        var now = DateTimeOffset.UtcNow;

        for (var tileAttempt = 0; tileAttempt < 10 && tappableToRedeem is null; tileAttempt++)
        {
            var queryLat = (50.0 + tileAttempt * 0.01).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var queryLon = (14.0 + tileAttempt * 0.01).ToString(System.Globalization.CultureInfo.InvariantCulture);

            using var locationsResponse = await client.GetAsync($"/1/api/v1.1/locations/{queryLat}/{queryLon}", cancellationToken);
            await Assert.That(locationsResponse).IsOk();

            var locationsJson = await locationsResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var locationsResult = (locationsJson!["result"] ?? locationsJson["Result"]) as JsonObject;
            var activeLocations = (locationsResult!["activeLocations"] ?? locationsResult["ActiveLocations"]) as JsonArray;
            await Assert.That(activeLocations).IsNotNull();

            foreach (var locationNode in activeLocations!)
            {
                if (locationNode is JsonObject locObj)
                {
                    var locType = (locObj["type"] ?? locObj["Type"])?.GetValue<string>();
                    if (string.Equals(locType, "TAPPABLE", StringComparison.OrdinalIgnoreCase))
                    {
                        var spawnTimeStr = (locObj["spawnTime"] ?? locObj["SpawnTime"])?.GetValue<string>();
                        var expStr = (locObj["expirationTime"] ?? locObj["ExpirationTime"])?.GetValue<string>();

                        if (spawnTimeStr is not null && expStr is not null
                            && DateTimeOffset.TryParse(spawnTimeStr, System.Globalization.CultureInfo.InvariantCulture, out var st)
                            && DateTimeOffset.TryParse(expStr, System.Globalization.CultureInfo.InvariantCulture, out var exp)
                            && st <= now && exp > now)
                        {
                            tappableToRedeem = locObj;
                            break;
                        }
                    }
                }
            }

            if (tappableToRedeem is null)
            {
                foreach (var locationNode in activeLocations!)
                {
                    if (locationNode is JsonObject locObj && string.Equals((locObj["type"] ?? locObj["Type"])?.GetValue<string>(), "TAPPABLE", StringComparison.OrdinalIgnoreCase))
                    {
                        tappableToRedeem = locObj;
                        break;
                    }
                }
            }
        }

        await Assert.That(tappableToRedeem).IsNotNull();

        var tappableId = (tappableToRedeem!["id"] ?? tappableToRedeem["Id"])?.GetValue<string>();
        var tileId = (tappableToRedeem["tileId"] ?? tappableToRedeem["TileId"])?.GetValue<string>();
        var coordinate = (tappableToRedeem["coordinate"] ?? tappableToRedeem["Coordinate"]) as JsonObject;
        var lat = (coordinate!["latitude"] ?? coordinate["Latitude"])?.GetValue<double>() ?? 50.0;
        var lon = (coordinate["longitude"] ?? coordinate["Longitude"])?.GetValue<double>() ?? 14.0;

        await Assert.That(tappableId).IsNotNull();
        await Assert.That(tileId).IsNotNull();

        var latStr = lat.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var lonStr = lon.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var redeemPayload = $$"""
            {
                "Id": "{{tappableId}}",
                "PlayerCoordinate": {
                    "Latitude": {{latStr}},
                    "Longitude": {{lonStr}}
                }
            }
            """;

        using var redeemResponse = await client.PostAsync(
            $"/1/api/v1.1/tappables/{tileId}",
            new StringContent(redeemPayload, Encoding.UTF8, "application/json"),
            cancellationToken);

        await Assert.That(redeemResponse).IsOk();

        var redeemJson = await redeemResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(redeemJson).IsNotNull();

        var redeemResult = (redeemJson!["result"] ?? redeemJson["Result"]) as JsonObject;
        await Assert.That(redeemResult).IsNotNull();

        var token = (redeemResult!["token"] ?? redeemResult["Token"]) as JsonObject;
        await Assert.That(token).IsNotNull();

        var tokenType = (token!["clientType"] ?? token["ClientType"])?.GetValue<string>();
        await Assert.That(tokenType).IsEqualTo("redeemtappable");

        // attempting to redeem the same tappable again should return 400
        using var doubleRedeemResponse = await client.PostAsync(
            $"/1/api/v1.1/tappables/{tileId}",
            new StringContent(redeemPayload, Encoding.UTF8, "application/json"),
            cancellationToken);

        await Assert.That(doubleRedeemResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Tappables_Redeem_InvalidTileId_ReturnsBadRequest(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        var payload = $$"""
            {
                "Id": "{{Guid.NewGuid()}}",
                "PlayerCoordinate": {
                    "Latitude": 50.0,
                    "Longitude": 14.0
                }
            }
            """;

        using var response = await client.PostAsync(
            "/1/api/v1.1/tappables/invalid_tile_format",
            new StringContent(payload, Encoding.UTF8, "application/json"),
            cancellationToken);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Tappables_EncountersState_ReturnsValidStates(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        var encounterId = Guid.NewGuid();

        var payload = $$"""
            {
                "{{encounterId}}": "1_2"
            }
            """;

        using var response = await client.PostAsync(
            "/1/api/v1.1/multiplayer/encounters/state",
            new StringContent(payload, Encoding.UTF8, "application/json"),
            cancellationToken);

        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();

        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var stateEntry = (result![encounterId.ToString()] ?? result[encounterId.ToString().ToUpperInvariant()]) as JsonObject;
        await Assert.That(stateEntry).IsNotNull();

        var state = (stateEntry!["activeEncounterState"] ?? stateEntry["ActiveEncounterState"])?.GetValue<string>();
        await Assert.That(state).IsEqualTo("Pristine");
    }

    [Test]
    public async Task Tappables_Redeem_ExpiredTappable_ReturnsBadRequest(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        JsonObject? tappableToExpire = null;
        DateTimeOffset? expirationTime = null;
        var now = DateTimeOffset.UtcNow;

        for (var tileAttempt = 0; tileAttempt < 10 && tappableToExpire is null; tileAttempt++)
        {
            var queryLat = (51.0 + tileAttempt * 0.01).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var queryLon = (15.0 + tileAttempt * 0.01).ToString(System.Globalization.CultureInfo.InvariantCulture);

            using var locationsResponse = await client.GetAsync($"/1/api/v1.1/locations/{queryLat}/{queryLon}", cancellationToken);
            await Assert.That(locationsResponse).IsOk();

            var locationsJson = await locationsResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var locationsResult = (locationsJson!["result"] ?? locationsJson["Result"]) as JsonObject;
            var activeLocations = (locationsResult!["activeLocations"] ?? locationsResult["ActiveLocations"]) as JsonArray;

            foreach (var locationNode in activeLocations!)
            {
                if (locationNode is JsonObject locObj
                    && string.Equals((locObj["type"] ?? locObj["Type"])?.GetValue<string>(), "TAPPABLE", StringComparison.OrdinalIgnoreCase))
                {
                    var expStr = (locObj["expirationTime"] ?? locObj["ExpirationTime"])?.GetValue<string>();
                    if (expStr is not null
                        && DateTimeOffset.TryParse(expStr, System.Globalization.CultureInfo.InvariantCulture, out var exp)
                        && exp > now
                        && exp - now < TimeSpan.FromMinutes(45))
                    {
                        tappableToExpire = locObj;
                        expirationTime = exp;
                        break;
                    }
                }
            }
        }

        await Assert.That(tappableToExpire).IsNotNull();

        var tappableId = (tappableToExpire!["id"] ?? tappableToExpire["Id"])?.GetValue<string>();
        var tileId = (tappableToExpire["tileId"] ?? tappableToExpire["TileId"])?.GetValue<string>();
        var coordinate = (tappableToExpire["coordinate"] ?? tappableToExpire["Coordinate"]) as JsonObject;
        var lat = (coordinate!["latitude"] ?? coordinate["Latitude"])?.GetValue<double>() ?? 51.0;
        var lon = (coordinate["longitude"] ?? coordinate["Longitude"])?.GetValue<double>() ?? 15.0;

        var latStr = lat.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var lonStr = lon.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var redeemPayload = $$"""
            {
                "Id": "{{tappableId}}",
                "PlayerCoordinate": {
                    "Latitude": {{latStr}},
                    "Longitude": {{lonStr}}
                }
            }
            """;

        // Shift time past the tappable's expiration (while staying within the 1-hour Genoa token lifetime)
        var offsetPastExpiry = (expirationTime!.Value - DateTimeOffset.UtcNow) + TimeSpan.FromMinutes(1);
        SetTimeOffset(client, offsetPastExpiry);

        using var redeemResponse = await client.PostAsync(
            $"/1/api/v1.1/tappables/{tileId}",
            new StringContent(redeemPayload, Encoding.UTF8, "application/json"),
            cancellationToken);

        await Assert.That(redeemResponse.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test, NotInParallel(["boosts", "profile_rubies"])]
    public async Task Tappables_Redeem_EnforcesDistanceWithMargin_AndAppliesTappableRadiusBoost(CancellationToken cancellationToken)
    {
        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            boosts.MiniFigRecords = [with(StringComparer.Ordinal)];
            await UpsertStackableItemAsync(earthDb, TappableRadius2PotionItemId, 1, cancellationToken);
            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);

        var tappables = await FindActiveTappablesAsync(client, 52.0, 16.0, requiredCount: 3, cancellationToken);
        await Assert.That(tappables.Count).IsGreaterThanOrEqualTo(3);

        try
        {
            // 1. Without boosts (70m base + 5m margin = 75m): 85m fails, 73m succeeds (within small margin)
            var tappable1 = tappables[0];
            using (var farResp = await PostRedeemTappableAsync(client, tappable1.Id, tappable1.TileId, OffsetLatitudeMeters(tappable1.Lat, 85.0), tappable1.Lon, cancellationToken))
            {
                await Assert.That(farResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            }

            using (var marginResp = await PostRedeemTappableAsync(client, tappable1.Id, tappable1.TileId, OffsetLatitudeMeters(tappable1.Lat, 73.0), tappable1.Lon, cancellationToken))
            {
                await Assert.That(marginResp).IsOk();
            }

            // 2. Minifig tappable radius boost (+35m -> 105m + 5m margin = 110m):
            // 100m fails before boost, 120m still fails with boost, 100m succeeds with boost
            var tappable2 = tappables[1];
            using (var beforeBoostResp = await PostRedeemTappableAsync(client, tappable2.Id, tappable2.TileId, OffsetLatitudeMeters(tappable2.Lat, 100.0), tappable2.Lon, cancellationToken))
            {
                await Assert.That(beforeBoostResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            }

            var miniTagId = "dist-" + Guid.NewGuid().ToString("N")[..8];
            using (var activateMiniResp = await client.PostAsync($"/1/api/v1.1/boosts/minifigs/{SeekingDolphinMiniFigProductId}/{miniTagId}/activate", null, cancellationToken))
            {
                await Assert.That(activateMiniResp).IsOk();
            }

            using (var beyondMiniResp = await PostRedeemTappableAsync(client, tappable2.Id, tappable2.TileId, OffsetLatitudeMeters(tappable2.Lat, 120.0), tappable2.Lon, cancellationToken))
            {
                await Assert.That(beyondMiniResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            }

            using (var withinMiniResp = await PostRedeemTappableAsync(client, tappable2.Id, tappable2.TileId, OffsetLatitudeMeters(tappable2.Lat, 100.0), tappable2.Lon, cancellationToken))
            {
                await Assert.That(withinMiniResp).IsOk();
            }

            // 3. Potion tappable radius lvl 2 (+53m -> 123m + 5m margin = 128m):
            // 140m fails, 120m succeeds
            var tappable3 = tappables[2];
            using (var activatePotionResp = await client.PostAsync($"/1/api/v1.1/boosts/potions/{TappableRadius2PotionItemId}/activate", null, cancellationToken))
            {
                await Assert.That(activatePotionResp).IsOk();
            }

            using (var beyondPotionResp = await PostRedeemTappableAsync(client, tappable3.Id, tappable3.TileId, OffsetLatitudeMeters(tappable3.Lat, 140.0), tappable3.Lon, cancellationToken))
            {
                await Assert.That(beyondPotionResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            }

            using (var withinPotionResp = await PostRedeemTappableAsync(client, tappable3.Id, tappable3.TileId, OffsetLatitudeMeters(tappable3.Lat, 120.0), tappable3.Lon, cancellationToken))
            {
                await Assert.That(withinPotionResp).IsOk();
            }
        }
        finally
        {
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            var boosts = await earthDb.Boosts.FirstAsync(b => b.Id == _fixture.ProfileId, cancellationToken);
            boosts.ActiveBoosts = new BoostsEF.ActiveBoost?[5];
            boosts.ActiveMiniFigs = new BoostsEF.ActiveMiniFig?[5];
            await earthDb.SaveChangesAsync(cancellationToken);
        }
    }

    private sealed record TestTappableLocation(string Id, string TileId, double Lat, double Lon, string Icon);

    private static double OffsetLatitudeMeters(double lat, double meters)
        => lat + (meters / 6_371_000.0) * (180.0 / Math.PI);

    private static Task<HttpResponseMessage> PostRedeemTappableAsync(
        HttpClient client,
        string tappableId,
        string tileId,
        double playerLat,
        double playerLon,
        CancellationToken cancellationToken)
    {
        var latStr = playerLat.ToString(CultureInfo.InvariantCulture);
        var lonStr = playerLon.ToString(CultureInfo.InvariantCulture);

        var payload = $$"""
            {
                "Id": "{{tappableId}}",
                "PlayerCoordinate": {
                    "Latitude": {{latStr}},
                    "Longitude": {{lonStr}}
                }
            }
            """;

        return client.PostAsync(
            $"/1/api/v1.1/tappables/{tileId}",
            new StringContent(payload, Encoding.UTF8, "application/json"),
            cancellationToken);
    }

    private static async Task<List<TestTappableLocation>> FindActiveTappablesAsync(
        HttpClient client,
        double startLat,
        double startLon,
        int requiredCount,
        CancellationToken cancellationToken,
        Func<string, bool>? iconFilter = null)
    {
        var found = new List<TestTappableLocation>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow;

        for (var tileAttempt = 0; tileAttempt < 20 && found.Count < requiredCount; tileAttempt++)
        {
            var queryLat = (startLat + tileAttempt * 0.01).ToString(CultureInfo.InvariantCulture);
            var queryLon = (startLon + tileAttempt * 0.01).ToString(CultureInfo.InvariantCulture);

            using var locationsResponse = await client.GetAsync($"/1/api/v1.1/locations/{queryLat}/{queryLon}", cancellationToken);
            await Assert.That(locationsResponse).IsOk();

            var locationsJson = await locationsResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var locationsResult = (locationsJson!["result"] ?? locationsJson["Result"]) as JsonObject;
            var activeLocations = (locationsResult!["activeLocations"] ?? locationsResult["ActiveLocations"]) as JsonArray;
            if (activeLocations is null)
            {
                continue;
            }

            foreach (var locationNode in activeLocations)
            {
                if (locationNode is not JsonObject locObj)
                {
                    continue;
                }

                var locType = (locObj["type"] ?? locObj["Type"])?.GetValue<string>();
                if (!string.Equals(locType, "TAPPABLE", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var spawnTimeStr = (locObj["spawnTime"] ?? locObj["SpawnTime"])?.GetValue<string>();
                var expStr = (locObj["expirationTime"] ?? locObj["ExpirationTime"])?.GetValue<string>();
                if (spawnTimeStr is null || expStr is null
                    || !DateTimeOffset.TryParse(spawnTimeStr, CultureInfo.InvariantCulture, out var st)
                    || !DateTimeOffset.TryParse(expStr, CultureInfo.InvariantCulture, out var exp)
                    || st > now || exp <= now)
                {
                    continue;
                }

                var icon = (locObj["icon"] ?? locObj["Icon"])?.GetValue<string>() ?? "";
                if (iconFilter is not null && !iconFilter(icon))
                {
                    continue;
                }

                var id = (locObj["id"] ?? locObj["Id"])?.GetValue<string>();
                var tileId = (locObj["tileId"] ?? locObj["TileId"])?.GetValue<string>();
                var coordinate = (locObj["coordinate"] ?? locObj["Coordinate"]) as JsonObject;
                if (id is null || tileId is null || coordinate is null || !seenIds.Add(id))
                {
                    continue;
                }

                var lat = (coordinate["latitude"] ?? coordinate["Latitude"])!.GetValue<double>();
                var lon = (coordinate["longitude"] ?? coordinate["Longitude"])!.GetValue<double>();
                found.Add(new TestTappableLocation(id, tileId, lat, lon, icon));

                if (found.Count >= requiredCount)
                {
                    break;
                }
            }
        }

        return found;
    }
}
