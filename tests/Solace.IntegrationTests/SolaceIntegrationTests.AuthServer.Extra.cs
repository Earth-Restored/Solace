using System.Net;
using System.Text;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    [Test]
    public async Task AuthServer_Logout_And_PlayfabDataReload_Succeed(CancellationToken cancellationToken)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { BaseAddress = _fixture.AuthServerClient.BaseAddress };

        using var logoutResp = await client.GetAsync("/logout", cancellationToken);
        var isOkOrRedirect = logoutResp.StatusCode is HttpStatusCode.OK or HttpStatusCode.Found or HttpStatusCode.Redirect;
        await Assert.That(isOkOrRedirect).IsTrue();

        // Trigger PlayfabDataReloader via EventBus (exercises CatalogService.ClearCache under real SemaphoreSlim)
        var published = await _fixture.EventBus.PublishAsync("playfab", "shop_data_updated", "reload", cancellationToken);
        await Assert.That(published).IsTrue();
    }

    [Test]
    public async Task AuthServer_PlayfabExtraEndpoints_ReturnExpectedResponses(CancellationToken cancellationToken)
    {
        var (sessionTicket, data, _) = await GetPlayfabSessionTicketAsync(cancellationToken);
        var entityToken = data["EntityToken"]!["EntityToken"]!.GetValue<string>();

        // SearchStores
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Catalog/SearchStores"))
        {
            req.Headers.Add("X-EntityToken", entityToken);
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var resp = await _fixture.AuthServerClient.SendAsync(req, cancellationToken);
            await Assert.That(resp).IsOk();
        }

        // GetPlayerStatistics (empty body + explicit names)
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Client/GetPlayerStatistics"))
        {
            req.Headers.Add("X-Authorization", sessionTicket);
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var resp = await _fixture.AuthServerClient.SendAsync(req, cancellationToken);
            await Assert.That(resp).IsOk();
        }

        using (var req = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Client/GetPlayerStatistics"))
        {
            req.Headers.Add("X-Authorization", sessionTicket);
            req.Content = new StringContent("""{"StatisticNames":["BlocksPlaced","MobsKilled"]}""", Encoding.UTF8, "application/json");
            using var resp = await _fixture.AuthServerClient.SendAsync(req, cancellationToken);
            await Assert.That(resp).IsOk();
        }

        // WritePlayerEvent
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Client/WritePlayerEvent"))
        {
            req.Headers.Add("X-Authorization", sessionTicket);
            req.Content = new StringContent("""{"EventName":"test_event"}""", Encoding.UTF8, "application/json");
            using var resp = await _fixture.AuthServerClient.SendAsync(req, cancellationToken);
            await Assert.That(resp).IsOk();
        }

        // WriteTelemetryEvents
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Event/WriteTelemetryEvents"))
        {
            req.Headers.Add("X-EntityToken", entityToken);
            req.Content = new StringContent("""{"Events":[]}""", Encoding.UTF8, "application/json");
            using var resp = await _fixture.AuthServerClient.SendAsync(req, cancellationToken);
            await Assert.That(resp).IsOk();
        }

        // GetVirtualCurrencies
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/inventory/GetVirtualCurrencies"))
        {
            req.Headers.Add("X-EntityToken", entityToken);
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var resp = await _fixture.AuthServerClient.SendAsync(req, cancellationToken);
            await Assert.That(resp).IsOk();
        }

        // SetObjects (for title_player_account returns BadRequest; mismatched entity is rejected)
        var entityId = data["EntityToken"]!["Entity"]!["Id"]!.GetValue<string>();
        var entityType = data["EntityToken"]!["Entity"]!["Type"]!.GetValue<string>();
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Object/SetObjects"))
        {
            req.Headers.Add("X-EntityToken", entityToken);
            req.Content = new StringContent($$"""{"Entity":{"Id":"{{entityId}}","Type":"{{entityType}}"},"ExpectedProfileVersion":1,"Objects":[]}""", Encoding.UTF8, "application/json");
            using var resp = await _fixture.AuthServerClient.SendAsync(req, cancellationToken);
            var expected = entityType == "master_player_account" ? HttpStatusCode.OK : HttpStatusCode.BadRequest;
            await Assert.That(resp.StatusCode).IsEqualTo(expected);
        }

        using (var req = new HttpRequestMessage(HttpMethod.Post, "/20CA2.playfabapi.com/Object/SetObjects"))
        {
            req.Headers.Add("X-EntityToken", entityToken);
            req.Content = new StringContent($$"""{"Entity":{"Id":"OTHER","Type":"{{entityType}}"},"ExpectedProfileVersion":1,"Objects":[]}""", Encoding.UTF8, "application/json");
            using var resp = await _fixture.AuthServerClient.SendAsync(req, cancellationToken);
            var rejected = resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest;
            await Assert.That(rejected).IsTrue();
        }
    }
}
