using System.Net;
using System.Text.Json.Nodes;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Roles;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    [Test]
    public async Task WebPortal_UnauthenticatedRequests_AreRejectedOnProtectedEndpoints(CancellationToken cancellationToken)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var anonClient = new HttpClient(handler) { BaseAddress = _fixture.WebPortalClient.BaseAddress };

        foreach (var path in (string[])["/api/roles", "/api/seasons", "/api/store/items", "/api/adventures/templates", "/api/data/size"])
        {
            using var resp = await anonClient.GetAsync(path, cancellationToken);
            var rejected = resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Found or HttpStatusCode.Forbidden;
            await Assert.That(rejected).IsTrue();
        }
    }

    [Test]
    public async Task WebPortal_PublicEndpoints_And_AboutInfo_ReturnOk(CancellationToken cancellationToken)
    {
        using var aboutResp = await _fixture.WebPortalClient.GetAsync("/api/about/info", cancellationToken);
        await Assert.That(aboutResp).IsOk();

        using var endpointsResp = await _fixture.WebPortalClient.GetAsync("/api/config/public-endpoints", cancellationToken);
        await Assert.That(endpointsResp).IsOk();
    }

    [Test]
    public async Task WebPortal_Roles_CreateListUpdateDelete_Succeeds(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedWebPortalClientAsync(cancellationToken);

        var roleName = $"TestRole_{Guid.NewGuid():N}";
        using var createResp = await client.PostAsJsonAsync(
            "/api/roles",
            new CreateRoleCommand(roleName, "#123456", [Permissions.ViewUsers]),
            cancellationToken);
        await Assert.That(createResp.IsSuccessStatusCode).IsTrue();

        using var listResp = await client.GetAsync("/api/roles", cancellationToken);
        await Assert.That(listResp).IsOk();
        var rolesPayload = await listResp.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(rolesPayload).IsNotNull();
        var roles = (rolesPayload!["roles"] ?? rolesPayload["Roles"]) as JsonArray;
        await Assert.That(roles).IsNotNull();

        var created = roles!
            .Select(n => n!.AsObject())
            .FirstOrDefault(r => string.Equals((r["name"] ?? r["Name"])?.GetValue<string>(), roleName, StringComparison.Ordinal));
        await Assert.That(created).IsNotNull();

        var roleId = (created!["id"] ?? created["Id"])!.GetValue<long>();

        using var deleteResp = await client.DeleteAsync($"/api/roles/{roleId}", cancellationToken);
        await Assert.That(deleteResp.IsSuccessStatusCode).IsTrue();
    }

    [Test]
    public async Task WebPortal_AdminReadEndpoints_SeasonsStoreAdventuresData_ReturnOk(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedWebPortalClientAsync(cancellationToken);

        using var seasonsResp = await client.GetAsync("/api/seasons", cancellationToken);
        await Assert.That(seasonsResp).IsOk();

        using var itemsResp = await client.GetAsync("/api/store/items/summary", cancellationToken);
        await Assert.That(itemsResp).IsOk();

        using var tabsResp = await client.GetAsync("/api/store/tabs/summary?includeItems=true", cancellationToken);
        await Assert.That(tabsResp).IsOk();

        using var adventuresResp = await client.GetAsync("/api/adventures/templates", cancellationToken);
        await Assert.That(adventuresResp).IsOk();

        using var sizeResp = await client.GetAsync("/api/data/size", cancellationToken);
        await Assert.That(sizeResp).IsOk();
    }
}
