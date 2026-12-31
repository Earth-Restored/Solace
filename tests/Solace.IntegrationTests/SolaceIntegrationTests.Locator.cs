using System.Text.Json.Nodes;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    [Test]
    [Arguments("/player/environment")]
    [Arguments("/api/v1.0/player/environment")]
    [Arguments("/api/v1.1/player/environment")]
    public async Task Locator_GetEnvironment_AllRoutesReturnProductionConfig(string route, CancellationToken cancellationToken)
    {
        using var response = await _fixture.LocatorClient.GetAsync(route, cancellationToken);

        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();

        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var serviceEnvs = (result!["serviceEnvironments"] ?? result["ServiceEnvironments"]) as JsonObject;
        await Assert.That(serviceEnvs).IsNotNull();
        var prod = (serviceEnvs!["production"] ?? serviceEnvs["Production"]) as JsonObject;
        await Assert.That(prod).IsNotNull();
        await Assert.That((prod!["playfabTitleId"] ?? prod["PlayfabTitleId"])?.GetValue<string>()).IsEqualTo("20CA2");
        await Assert.That((prod["serviceUri"] ?? prod["ServiceUri"])?.GetValue<string>()).IsNotEmpty();
        await Assert.That((prod["cdnUri"] ?? prod["CdnUri"])?.GetValue<string>()).IsNotEmpty();
    }

    [Test]
    public async Task Locator_GetEnvironment_HonorsForwardedHeaders(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1.1/player/environment");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "play.solace.example");

        using var response = await _fixture.LocatorClient.SendAsync(request, cancellationToken);
        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var prod = ((json!["result"] ?? json["Result"])!["serviceEnvironments"] ?? (json["result"] ?? json["Result"])!["ServiceEnvironments"])!["production"];
        var serviceUri = (prod!["serviceUri"] ?? prod["ServiceUri"])?.GetValue<string>();
        await Assert.That(serviceUri).IsNotNull();
        // X-Forwarded-Proto is honored while X-Forwarded-Host is intentionally ignored (INF-M1)
        await Assert.That(serviceUri!).StartsWith("https://");
        await Assert.That(serviceUri!).DoesNotContain("play.solace.example");
    }
}
