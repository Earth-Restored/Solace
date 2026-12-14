using System.Net;
using System.Text;
using System.Text.Json.Nodes;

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
}
