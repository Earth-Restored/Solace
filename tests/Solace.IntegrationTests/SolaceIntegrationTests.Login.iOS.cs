using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.AuthServer.Features.Common;
using Solace.AuthServer.Features.XboxLive;
using Solace.Common.Asp;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    private const string IosAppId = "0000000040281e53";
    private const string IosTitleId = "1712756451";
    private const string IosRedirectUri = "ms-xal-0000000040281e53://auth";

    [Test]
    public async Task Login_iOS_DeviceAuth_WithoutRpsTicket(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        using var response = await _fixture.AuthServerClient.PostAsync("/device.auth.xboxlive.com/device/authenticate", new StringContent("""
            {
                "Properties": {
                    "AuthMethod": "ProofOfPossession",
                    "ProofKey": {
                        "alg": "ES256",
                        "crv": "P-256",
                        "kty": "EC",
                        "use": "sig",
                        "x": "xxx",
                        "y": "xxx"
                    }
                },
                "RelyingParty": "http://auth.xboxlive.com",
                "TokenType": "JWT"
            }
            """, Encoding.UTF8, "application/json"), cancellationToken);

        await Assert.That(response).IsOk();

        var responseJson = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(responseJson).IsNotNull();

        var token = responseJson!["Token"]?.GetValue<string>();
        await Assert.That(token).IsNotNullOrWhiteSpace();
        await Assert.That(JwtUtils.Verify<AuthToken>(token!, cryptoSecrets.LiveAuthTokenSecret, NullLogger.Instance, TimeProvider.System, allowExpired: false)?.Data)
            .IsTypeOf<DeviceToken>();
    }

    [Test]
    public async Task Login_iOS_TitleAuth_WithoutRpsTicket(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        var deviceToken = JwtUtils.Sign<AuthToken>(new DeviceToken()
        {
            Did = "F700F376F3793B3A",
        }, cryptoSecrets.LiveAuthTokenSecret, ValidityDatePair.Create(5, TimeProvider.System));

        using var response = await _fixture.AuthServerClient.PostAsync("/title.auth.xboxlive.com/title/authenticate", new StringContent($$"""
            {
                "Properties": {
                    "AuthMethod": "RPS",
                    "DeviceToken": "{{deviceToken}}"
                },
                "RelyingParty": "http://auth.xboxlive.com",
                "TokenType": "JWT"
            }
            """, Encoding.UTF8, "application/json"), cancellationToken);

        await Assert.That(response).IsOk();

        var responseJson = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(responseJson).IsNotNull();

        var token = responseJson!["Token"]?.GetValue<string>();
        await Assert.That(token).IsNotNullOrWhiteSpace();
        await Assert.That(JwtUtils.Verify<AuthToken>(token!, cryptoSecrets.LiveAuthTokenSecret, NullLogger.Instance, TimeProvider.System, allowExpired: false)?.Data)
            .IsTypeOf<TitleToken>();
    }

    [Test]
    public async Task Login_iOS_Sisu_Flow(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        var deviceToken = JwtUtils.Sign<AuthToken>(new DeviceToken()
        {
            Did = "F700F376F3793B3A",
        }, cryptoSecrets.LiveAuthTokenSecret, ValidityDatePair.Create(5, TimeProvider.System));

        // 1. sisu authenticate rejects invalid redirect URI
        using (var badRedirectResp = await _fixture.AuthServerClient.PostAsync("/sisu.xboxlive.com/authenticate", new StringContent($$"""
            {
                "AppId": "{{IosAppId}}",
                "RedirectUri": "https://example.com/callback",
                "DeviceToken": "{{deviceToken}}"
            }
            """, Encoding.UTF8, "application/json"), cancellationToken))
        {
            await Assert.That(badRedirectResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }

        // 2. sisu authenticate succeeds and emits unescaped & in MsaOauthRedirect
        using var authResponse = await _fixture.AuthServerClient.PostAsync("/sisu.xboxlive.com/authenticate", new StringContent($$"""
            {
                "AppId": "{{IosAppId}}",
                "RedirectUri": "{{IosRedirectUri}}",
                "DeviceToken": "{{deviceToken}}",
                "Sandbox": "RETAIL",
                "Query": {
                    "state": "test-state-123"
                }
            }
            """, Encoding.UTF8, "application/json"), cancellationToken);

        await Assert.That(authResponse).IsOk();
        await Assert.That(authResponse.Headers.Contains("X-SessionId")).IsTrue();

        var authBody = await authResponse.Content.ReadAsStringAsync(cancellationToken);
        await Assert.That(authBody).DoesNotContain(@"\u0026");

        var authJson = JsonSerializer.Deserialize<JsonObject>(authBody);
        await Assert.That(authJson).IsNotNull();

        var redirectUrl = authJson!["MsaOauthRedirect"]?.GetValue<string>();
        await Assert.That(redirectUrl).IsNotNullOrWhiteSpace();
        await Assert.That(redirectUrl!).Contains("/login.live.com/ppsecure/oauth20_authorize.srf");
        await Assert.That(redirectUrl).Contains("client_id=" + IosAppId);
        await Assert.That(redirectUrl).Contains("response_type=code");
        await Assert.That(redirectUrl).Contains("state=test-state-123");

        // 3. oauth20_authorize.srf renders the login page and preserves returnUrl
        var authorizeUri = new Uri(redirectUrl!);
        using var authorizePageResp = await _fixture.AuthServerClient.GetAsync(authorizeUri.PathAndQuery, cancellationToken);
        await Assert.That(authorizePageResp).IsOk();
        var authorizeHtml = await authorizePageResp.Content.ReadAsStringAsync(cancellationToken);
        await Assert.That(authorizeHtml).Contains("/login?returnUrl=");

        // 4. oauth20_token.srf rejects reusing a Live UserToken JWT as an authorization_code (codes must be single-use)
        var liveUserToken = JwtUtils.Sign(
            new AuthServer.Features.Live.Login.UserToken(_fixture.ProfileId, IntegrationTestsFixture.ProfileUsername),
            cryptoSecrets.LoginUserTokenSecret,
            ValidityDatePair.Create(5, TimeProvider.System));

        using (var rejectedCodeResp = await _fixture.AuthServerClient.PostAsync("/login.live.com/oauth20_token.srf", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("grant_type", "authorization_code"),
            new KeyValuePair<string, string>("code", liveUserToken),
        ]), cancellationToken))
        {
            await Assert.That(rejectedCodeResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }

        // 5. oauth20_token.srf exchanges Live UserToken via refresh_token grant for XboxTicketToken (access_token) and refresh_token
        using var tokenResponse = await _fixture.AuthServerClient.PostAsync("/login.live.com/oauth20_token.srf", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("grant_type", "refresh_token"),
            new KeyValuePair<string, string>("refresh_token", liveUserToken),
        ]), cancellationToken);

        await Assert.That(tokenResponse).IsOk();

        var tokenJson = await tokenResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(tokenJson).IsNotNull();
        await Assert.That(tokenJson!["token_type"]?.GetValue<string>()).IsEqualTo("bearer");
        await Assert.That(tokenJson["user_id"]?.GetValue<string>()).IsEqualTo(_fixture.ProfileId.ToString("N"));

        var accessToken = tokenJson["access_token"]?.GetValue<string>();
        var refreshToken = tokenJson["refresh_token"]?.GetValue<string>();
        await Assert.That(accessToken).IsNotNullOrWhiteSpace();
        await Assert.That(refreshToken).IsNotNullOrWhiteSpace();

        await Assert.That(JwtUtils.Verify<XboxTicketToken>(accessToken!, cryptoSecrets.LoginXboxTokenSecret, NullLogger.Instance, TimeProvider.System, allowExpired: false)).IsNotNull();

        // 5. oauth20_token.srf also supports refresh_token grant
        using var refreshResponse = await _fixture.AuthServerClient.PostAsync("/login.live.com/oauth20_token.srf", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("grant_type", "refresh_token"),
            new KeyValuePair<string, string>("refresh_token", refreshToken!),
        ]), cancellationToken);

        await Assert.That(refreshResponse).IsOk();

        // 6. sisu authorize exchanges DeviceToken + t=<access_token> for Title/User/XSTS tokens
        using var sisuAuthorizeResponse = await _fixture.AuthServerClient.PostAsync("/sisu.xboxlive.com/authorize", new StringContent($$"""
            {
                "AccessToken": "t={{accessToken}}",
                "AppId": "{{IosAppId}}",
                "DeviceToken": "{{deviceToken}}",
                "Sandbox": "RETAIL",
                "UseModernGamertag": true
            }
            """, Encoding.UTF8, "application/json"), cancellationToken);

        await Assert.That(sisuAuthorizeResponse).IsOk();

        var sisuAuthorizeJson = await sisuAuthorizeResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(sisuAuthorizeJson).IsNotNull();

        var tid = sisuAuthorizeJson!["TitleToken"]?["DisplayClaims"]?["xti"]?["tid"]?.GetValue<string>();
        await Assert.That(tid).IsEqualTo(IosTitleId);

        var xid = sisuAuthorizeJson["AuthorizationToken"]?["DisplayClaims"]?["xui"]?[0]?["xid"]?.GetValue<string>();
        await Assert.That(xid).IsEqualTo(XuidUtils.ToNumericString(_fixture.ProfileId));

        var xapiToken = sisuAuthorizeJson["AuthorizationToken"]?["Token"]?.GetValue<string>();
        await Assert.That(xapiToken).IsNotNullOrWhiteSpace();
        await Assert.That(JwtUtils.Verify<XapiToken>(xapiToken!, cryptoSecrets.LiveXapiTokenSecret, NullLogger.Instance, TimeProvider.System, allowExpired: false)).IsNotNull();

        var webPage = sisuAuthorizeJson["WebPage"]?.GetValue<string>();
        await Assert.That(webPage).IsNotNull();
        await Assert.That(webPage!).EndsWith("/sisu.xboxlive.com/client");

        // 7. sisu client & oauth20_logout redirect back to ms-xal-
        using var noRedirectHandler = new HttpClientHandler { AllowAutoRedirect = false };
        using var noRedirectClient = new HttpClient(noRedirectHandler) { BaseAddress = _fixture.AuthServerClient.BaseAddress };

        using var clientRedirectResp = await noRedirectClient.GetAsync($"/sisu.xboxlive.com/client?redirect={Uri.EscapeDataString(IosRedirectUri)}&state=abc", cancellationToken);
        await Assert.That(clientRedirectResp.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(clientRedirectResp.Headers.Location?.OriginalString).IsEqualTo($"{IosRedirectUri}?state=abc");

        using var logoutRedirectResp = await noRedirectClient.GetAsync($"/login.live.com/oauth20_logout.srf?redirect_uri={Uri.EscapeDataString(IosRedirectUri)}&state=xyz", cancellationToken);
        await Assert.That(logoutRedirectResp.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(logoutRedirectResp.Headers.Location?.OriginalString).IsEqualTo($"{IosRedirectUri}?state=xyz");
    }

    [Test]
    public async Task Login_iOS_Xsts_NormalizedRelyingParty_ReturnsNumericXid(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        var titleToken = JwtUtils.Sign<AuthToken>(new TitleToken { Tid = IosTitleId }, cryptoSecrets.LiveAuthTokenSecret, ValidityDatePair.Create(5, TimeProvider.System));
        var userToken = JwtUtils.Sign<AuthToken>(new UserToken
        {
            Xid = _fixture.ProfileId,
            Uhs = _fixture.ProfileId,
            UserId = _fixture.ProfileId,
            Username = IntegrationTestsFixture.ProfileUsername,
        }, cryptoSecrets.LiveAuthTokenSecret, ValidityDatePair.Create(5, TimeProvider.System));
        var deviceToken = JwtUtils.Sign<AuthToken>(new DeviceToken { Did = "F700F376F3793B3A" }, cryptoSecrets.LiveAuthTokenSecret, ValidityDatePair.Create(5, TimeProvider.System));

        using var response = await _fixture.AuthServerClient.PostAsync("/xsts.auth.xboxlive.com/xsts/authorize", new StringContent($$"""
            {
                "Properties": {
                    "DeviceToken": "{{deviceToken}}",
                    "SandboxId": "RETAIL",
                    "TitleToken": "{{titleToken}}",
                    "UserTokens": [
                        "{{userToken}}"
                    ]
                },
                "RelyingParty": "http://localhost:8088/xboxlive.com",
                "TokenType": "JWT"
            }
            """, Encoding.UTF8, "application/json"), cancellationToken);

        await Assert.That(response).IsOk();

        var responseJson = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(responseJson).IsNotNull();

        var xid = responseJson!["DisplayClaims"]?["xui"]?[0]?["xid"]?.GetValue<string>();
        await Assert.That(xid).IsEqualTo(XuidUtils.ToNumericString(_fixture.ProfileId));
    }

    [Test]
    public async Task Login_iOS_NumericXuid_Endpoints(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();
        var numericXuid = XuidUtils.ToNumericString(_fixture.ProfileId);

        // Profile settings by xuid(...)
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/profile.xboxlive.com/users/xuid({numericXuid})/profile/settings?settings=Gamertag"))
        {
            AddXBLAuth(request, cryptoSecrets);
            using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);
            await Assert.That(response).IsOk();

            var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var user = json?["profileUsers"]?[0] as JsonObject;
            await Assert.That(user?["id"]?.GetValue<string>()).IsEqualTo(numericXuid);
            await Assert.That(user?["hostId"]?.GetValue<string>()).IsEqualTo(numericXuid);
        }

        // Batch profile settings with numeric xuid
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/profile.xboxlive.com/users/batch/profile/settings"))
        {
            AddXBLAuth(request, cryptoSecrets);
            request.Content = new StringContent($$"""
                {
                    "settings": ["Gamertag"],
                    "userIds": ["{{numericXuid}}"]
                }
                """, Encoding.UTF8, "application/json");
            using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);
            await Assert.That(response).IsOk();

            var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var user = json?["profileUsers"]?[0] as JsonObject;
            await Assert.That(user?["id"]?.GetValue<string>()).IsEqualTo(numericXuid);
        }

        // Privacy avoid & mute
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/privacy.xboxlive.com/users/xuid({numericXuid})/people/avoid"))
        {
            AddXBLAuth(request, cryptoSecrets);
            using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);
            await Assert.That(response).IsOk();
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/privacy.xboxlive.com/users/xuid({numericXuid})/people/mute"))
        {
            AddXBLAuth(request, cryptoSecrets);
            using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);
            await Assert.That(response).IsOk();
        }

        // Userpresence set & get
        using (var request = new HttpRequestMessage(HttpMethod.Post, $"/userpresence.xboxlive.com/users/xuid({numericXuid})/devices/current/titles/current"))
        {
            AddXBLAuth(request, cryptoSecrets);
            request.Content = new StringContent("""{"state":"Active"}""", Encoding.UTF8, "application/json");
            using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);
            await Assert.That(response).IsOk();
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/userpresence.xboxlive.com/users/xuid({numericXuid})"))
        {
            AddXBLAuth(request, cryptoSecrets);
            using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);
            await Assert.That(response).IsOk();

            var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            await Assert.That(json?["xuid"]?.GetValue<string>()).IsEqualTo(numericXuid);
        }
    }

    [Test]
    public async Task Login_iOS_TitleMgt_Current_And_IosTitleId(CancellationToken cancellationToken)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        var cryptoSecrets = await earthDb.GetOrInitializeSecretsAsync();

        foreach (var title in new[] { "current", IosTitleId })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/title.mgt.xboxlive.com/titles/{title}/endpoints");
            AddXBLAuth(request, cryptoSecrets);

            using var response = await _fixture.AuthServerClient.SendAsync(request, cancellationToken);
            await Assert.That(response).IsOk();

            var result = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            var endpoints = result?["EndPoints"] as JsonArray;
            await Assert.That(endpoints).IsNotNull();
            await Assert.That(endpoints!.Count).IsGreaterThan(0);
        }
    }

    [Test]
    public async Task Login_iOS_Playfab_AlternateTitlePrefix_And_IosCatalogFilter(CancellationToken cancellationToken)
    {
        // Alternate PlayFab title prefix (11509.playfabapi.com) used by iOS for LoginWithCustomID
        using (var response = await _fixture.AuthServerClient.PostAsync("/11509.playfabapi.com/Client/LoginWithCustomID", new StringContent("""
            {
                "CreateAccount": true,
                "CustomId": "ios-test-custom-id",
                "TitleId": "11509"
            }
            """, Encoding.UTF8, "application/json"), cancellationToken))
        {
            await Assert.That(response).IsOk();

            var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
            await Assert.That(json).IsNotNull();
            await Assert.That(json!["code"]?.GetValue<int>()).IsEqualTo(403);
            await Assert.That(json["error"]?.GetValue<string>()).IsEqualTo("NotAuthorizedByTitle");
        }

        // Catalog search with iOS platform filter (PR #51)
        using (var response = await _fixture.AuthServerClient.PostAsync("/20CA2.playfabapi.com/Catalog/Search", new StringContent("""
            {
                "Count": true,
                "Filter": "platforms/any(tp: tp eq 'ios.store' and tp eq 'title.earth')",
                "Top": 10
            }
            """, Encoding.UTF8, "application/json"), cancellationToken))
        {
            var data = await ValidatePlayfabResponse(response, cancellationToken);
            var items = data["Items"] as JsonArray;
            await Assert.That(items).IsNotNull();
            await Assert.That(items!.Count).IsGreaterThan(0);
        }
    }

    [Test]
    public async Task Login_iOS_MasterLocContents_HasNoBom(CancellationToken cancellationToken)
    {
        using var response = await _fixture.AuthServerClient.GetAsync("/playfab/master_loc_contents.json", cancellationToken);
        await Assert.That(response).IsOk();

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        await Assert.That(bytes.Length).IsGreaterThan(3);

        var hasBom = bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        await Assert.That(hasBom).IsFalse();

        using var doc = JsonDocument.Parse(bytes);
        await Assert.That(doc.RootElement.ValueKind).IsEqualTo(JsonValueKind.Object);
    }
}
