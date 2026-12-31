using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.AuthServer.Features.Common;
using Solace.AuthServer.Features.PlayfabApi;
using Solace.Common.Asp;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private async Task<(string SessionTicket, JsonObject Data, CryptoSecrets CryptoSecrets)> GetPlayfabSessionTicketAsync(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        var xboxToken = JwtUtils.Sign(new PlayfabXboxToken(_fixture.ProfileId), cryptoSecrets.LivePlayfabTokenSecret, ValidityDatePair.Create(5, TimeProvider.System));

        using var response = await _fixture.AuthServerClient.PostAsync("/20CA2.playfabapi.com/Client/LoginWithXbox?sdk=XPlatCppSdk-3.11.190520", new StringContent($$"""
            {
                "CreateAccount": true,
                "EncryptedRequest": null,
                "InfoRequestParameters": {
                    "GetCharacterInventories": false,
                    "GetCharacterList": false,
                    "GetPlayerProfile": true,
                    "GetPlayerStatistics": false,
                    "GetTitleData": false,
                    "GetUserAccountInfo": true,
                    "GetUserData": false,
                    "GetUserInventory": false,
                    "GetUserReadOnlyData": false,
                    "GetUserVirtualCurrency": false,
                    "PlayerStatisticNames": null,
                    "ProfileConstraints": null,
                    "TitleDataKeys": null,
                    "UserDataKeys": null,
                    "UserReadOnlyDataKeys": null
                },
                "PlayerSecret": null,
                "TitleId": "20CA2",
                "XboxToken": "XBL3.0 x={{_fixture.ProfileId}};{{xboxToken}}"
            }
            """, Encoding.UTF8, "application/json"), cancellationToken);

        var data = await ValidatePlayfabResponse(response, cancellationToken);

        var sessionTicket = data["SessionTicket"]?.GetValue<string>();
        await Assert.That(sessionTicket).IsNotNull();

        return (sessionTicket!, data, cryptoSecrets);
    }

    [Test]
    public async Task Login_Playfab_LoginWithXbox(CancellationToken cancellationToken)
    {
        var (sessionTicket, data, cryptoSecrets) = await GetPlayfabSessionTicketAsync(cancellationToken);

        var dashIndex = -1;

        for (var i = 0; i < 5; i++)
        {
            dashIndex = sessionTicket.IndexOf('-', dashIndex + 1);
        }

        await Assert.That(sessionTicket[..dashIndex]).WhenParsedInto<Guid>().IsEqualTo(_fixture.ProfileId);

        await Assert.That(JwtUtils.Verify<PlayfabSessionTicket>(sessionTicket[(dashIndex + 1)..], cryptoSecrets.PlayfabSessionTicketSecret, NullLogger.Instance, TimeProvider.System, allowExpired: false)).IsNotNull();

        var entityTokenObject = data["EntityToken"] as JsonObject;

        await Assert.That(entityTokenObject).IsNotNull();

        var entityToken = entityTokenObject["EntityToken"]?.GetValue<string>();

        await Assert.That(entityToken).IsNotNull();

        await Assert.That(JwtUtils.Verify<EntityToken>(entityToken, cryptoSecrets.PlayfabEntityTokenSecret, NullLogger.Instance, TimeProvider.System, allowExpired: false)).IsNotNull();

        var entityTokenExpiration = entityTokenObject["TokenExpiration"]?.GetValue<string>();

        await Assert.That(entityTokenExpiration).WhenParsedInto<DateTime>().IsAfter(DateTime.UtcNow);
    }

    [Test]
    public async Task Login_Playfab_GetEntityToken(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Authentication/GetEntityToken?sdk=XPlatCppSdk-3.11.190520");
        AddPlayfabAuth(request, cryptoSecrets);
        request.Content = new StringContent($$"""
            {
                "Entity": {
                    "Id": "{{_fixture.ProfileId}}",
                    "Type": "master_player_account"
                }
            }
            """, Encoding.UTF8, "application/json");

        using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);

        var result = await ValidatePlayfabResponse(response, cancellationToken);

        await Assert.That(result).IsNotNull();

        var notAfter = result["TokenExpiration"]?.GetValue<DateTime>();

        await Assert.That(notAfter)
            .IsNotNull()
            .And.IsAfter(DateTime.UtcNow);

        var token = result["EntityToken"]?.GetValue<string>();

        await Assert.That(token).IsNotNullOrWhiteSpace();

        await Assert.That(JwtUtils.Verify<EntityToken>(token!, cryptoSecrets.PlayfabEntityTokenSecret, NullLogger.Instance, TimeProvider.System, allowExpired: false)).IsNotNull();
    }

    [Test]
    public async Task Login_Playfab_GetUserPublisherData(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Client/GetUserPublisherData");

        var jwt = JwtUtils.Sign(new PlayfabSessionTicket(_fixture.ProfileId), cryptoSecrets.PlayfabSessionTicketSecret, ValidityDatePair.Create(5, TimeProvider.System));

        request.Headers.Add("X-Authorization", $"{_fixture.ProfileId}-{jwt}");

        request.Content = new StringContent($$"""
            {
                "Entity": {
                    "Id": "{{_fixture.ProfileId}}",
                    "Type": "master_player_account"
                },
                "Keys": [
                    "PlayFabCommerceEnabled"
                ]
            }
            """, Encoding.UTF8, "application/json");

        using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);

        var result = await ValidatePlayfabResponse(response, cancellationToken);

        await Assert.That(result).IsNotNull();

        await Assert.That(result["DataVersion"]?.GetValue<int>()).IsNotNull();

        var playfabCommerce = result["Data"]?["PlayFabCommerceEnabled"] as JsonObject;

        await Assert.That(playfabCommerce).IsNotNull();

        await Assert.That(playfabCommerce["Value"]?.GetValue<string>()).IsEqualTo("true");

        await Assert.That(playfabCommerce["Permission"]?.GetValue<string>()).IsEqualTo("Public");
    }

    [Test]
    public async Task Login_Playfab_GetPlayerStatistics(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();
        var jwt = JwtUtils.Sign(new PlayfabSessionTicket(_fixture.ProfileId), cryptoSecrets.PlayfabSessionTicketSecret, ValidityDatePair.Create(5, TimeProvider.System));

        await earthDb.PlayerStatistics
            .Where(statistics => statistics.Id == _fixture.ProfileId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(statistics => statistics.BlocksPlaced, 12)
                .SetProperty(statistics => statistics.MobsKilled, 5)
                .SetProperty(statistics => statistics.BuildplateSeconds, 90), cancellationToken);

        using var filteredRequest = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Client/GetPlayerStatistics");
        filteredRequest.Headers.Add("X-Authorization", $"{_fixture.ProfileId}-{jwt}");
        filteredRequest.Content = new StringContent("""
            {
                "StatisticNames": [
                    "BlocksPlaced",
                    "MobsKilled",
                    "BuildplateSeconds"
                ]
            }
            """, Encoding.UTF8, "application/json");

        using var filteredResponse = await _fixture.AuthServerClient.SendAsync(filteredRequest, cancellationToken);
        var filteredData = await ValidatePlayfabResponse(filteredResponse, cancellationToken);
        var filteredStatistics = filteredData["Statistics"] as JsonArray;

        await Assert.That(filteredStatistics).IsNotNull();
        await Assert.That(filteredStatistics!.Count).IsEqualTo(3);

        var statisticsMap = filteredStatistics
            .Select(node => node!.AsObject())
            .ToDictionary(
                statisticObject => statisticObject["StatisticName"]!.GetValue<string>(),
                statisticObject => statisticObject["Value"]!.GetValue<long>(),
                StringComparer.Ordinal);

        await Assert.That(statisticsMap["BlocksPlaced"]).IsEqualTo(12L);
        await Assert.That(statisticsMap["MobsKilled"]).IsEqualTo(5L);
        await Assert.That(statisticsMap["BuildplateSeconds"]).IsEqualTo(90L);

        using var allRequest = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Client/GetPlayerStatistics");
        allRequest.Headers.Add("X-Authorization", $"{_fixture.ProfileId}-{jwt}");
        allRequest.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        using var allResponse = await _fixture.AuthServerClient.SendAsync(allRequest, cancellationToken);
        var allData = await ValidatePlayfabResponse(allResponse, cancellationToken);
        var allStatistics = allData["Statistics"] as JsonArray;

        await Assert.That(allStatistics).IsNotNull();
        await Assert.That(allStatistics!.Count).IsEqualTo(13);
    }

    private void AddPlayfabAuth(HttpRequestMessage request, CryptoSecrets cryptoSecrets)
    {
        var jwt = JwtUtils.Sign(new EntityToken(_fixture.ProfileId, "title_player_account"), cryptoSecrets.PlayfabEntityTokenSecret, ValidityDatePair.Create(5, TimeProvider.System));

        request.Headers.Add("X-EntityToken", jwt);
    }

    private static async Task<JsonObject> ValidatePlayfabResponse(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);

        await Assert.That(json).IsNotNull();

        await Assert.That(json["code"]?.GetValue<int>()).IsEqualTo(200);
        await Assert.That(json["status"]?.GetValue<string>()).IsEqualTo("OK");

        var data = json["data"];

        await Assert.That(data).IsJsonObject();

        return (JsonObject)data!;
    }
}
