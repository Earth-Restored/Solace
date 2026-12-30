using System.Diagnostics;
using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Db.Earth;
using Solace.EventBus.Client;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Roles;
using Solace.WebPortal.Data;
using TUnit.Core.Interfaces;

namespace Solace.IntegrationTests;

public sealed class IntegrationTestsFixture : IAsyncInitializer, IAsyncDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(20);

    public const string AccountEmail = "login.tests@solace.com";
    public const string AccountPassword = "aA1234$";

    public const string ProfileUsername = "login_tests";
    public Guid ProfileId { get; private set; }

    public string EarthConnectionString { get; private set; } = null!;
    public string PlayfabConnectionString { get; private set; } = null!;

    public DistributedApplication App { get; private set; } = null!;
    public HttpClient AuthServerClient { get; private set; } = null!;
    public HttpClient WebPortalClient { get; private set; } = null!;
    public HttpClient ApiClient { get; private set; } = null!;
    public HttpClient LocatorClient { get; private set; } = null!;
    public HttpClient CdnClient { get; private set; } = null!;
    public EventBusClient EventBus { get; private set; } = null!;
    public string? GenoaToken { get; set; }

    public async Task InitializeAsync()
    {
        App = await AppHostExtensions.RunAsync(
            ["postgres", "db-setup", "event-bus", "auth-server", "object-store", "web-portal", "api-server", "tappable-generator", "locator", "cdn"],
            [
                // use default (localhost + port)
                "Shared:PublicEndpoints:WebPortal=",
                "Shared:PublicEndpoints:Locator=",
                "Shared:PublicEndpoints:AuthServer=",
                "Shared:PublicEndpoints:ApiServer=",
                "Shared:PublicEndpoints:Cdn=",
                "ApiServer:Challenges:TappableChallengeDropChance=1.0",
            ]);

        AuthServerClient = App.CreateHttpClient("auth-server", "http");
        WebPortalClient = App.CreateHttpClient("web-portal", "http");
        WebPortalClient.DefaultRequestHeaders.Add(CsrfConstants.HeaderName, CsrfConstants.HeaderValue);
        ApiClient = App.CreateHttpClient("api-server", "http");
        LocatorClient = App.CreateHttpClient("locator", "http");
        CdnClient = App.CreateHttpClient("cdn", "http");

        await App.ResourceNotifications.WaitForResourceHealthyAsync("auth-server")
            .WaitAsync(DefaultTimeout);

        await App.ResourceNotifications.WaitForResourceHealthyAsync("web-portal")
            .WaitAsync(DefaultTimeout);

        await App.ResourceNotifications.WaitForResourceHealthyAsync("api-server")
            .WaitAsync(DefaultTimeout);

        await App.ResourceNotifications.WaitForResourceHealthyAsync("tappable-generator")
            .WaitAsync(DefaultTimeout);

        await App.ResourceNotifications.WaitForResourceHealthyAsync("locator")
            .WaitAsync(DefaultTimeout);

        await App.ResourceNotifications.WaitForResourceHealthyAsync("cdn")
            .WaitAsync(DefaultTimeout);

        var eventBusEndpoint = App.GetEndpoint("event-bus", "http").ToString();
        EventBus = await EventBusClient.ConnectAsync(eventBusEndpoint, NullLogger.Instance);

        var webPortalConnectionString = await App.GetConnectionStringAsync("WebPortalDb");
        Debug.Assert(webPortalConnectionString is not null);

        await using var webPortalDb = ApplicationDbContext.CreateFromConnection(webPortalConnectionString);

        var user = new ApplicationUser()
        {
            UserName = AccountEmail,
            NormalizedUserName = AccountEmail.ToUpperOrdinal(),
            Email = AccountEmail,
            NormalizedEmail = AccountEmail.ToUpperOrdinal(),
            EmailConfirmed = true,
        };
        var passwordHasher = new PasswordHasher<ApplicationUser>();
        user.PasswordHash = passwordHasher.HashPassword(user, AccountPassword);

        webPortalDb.Users.Add(user);

        await webPortalDb.SaveChangesAsync();

        var ownerRole = await webPortalDb.Roles
            .AsNoTracking()
            .FirstAsync(role => role.Name == RoleConstants.Owner);

        webPortalDb.UserRoles.Add(new IdentityUserRole<long>()
        {
            UserId = user.Id,
            RoleId = ownerRole.Id,
        });

        await webPortalDb.SaveChangesAsync();

        var earthConnectionString = await App.GetConnectionStringAsync("EarthDb");
        Debug.Assert(earthConnectionString is not null);
        EarthConnectionString = earthConnectionString;

        var playfabConnectionString = await App.GetConnectionStringAsync("PlayfabDb");
        Debug.Assert(playfabConnectionString is not null);
        PlayfabConnectionString = playfabConnectionString;

        await using var earthDb = EarthDbContext.CreateFromConnection(earthConnectionString);

        var profile = await earthDb.GetOrCreateAccount(Guid.CreateVersion7(), null);
        profile.Username = ProfileUsername;
        profile.TutorialCompleted = true;
        profile.Tokens.Clear();
        await earthDb.SaveChangesAsync();

        ProfileId = profile.Id;
    }

    public async ValueTask DisposeAsync()
    {
        if (EventBus is not null)
        {
            await EventBus.DisposeAsync();
        }

        CdnClient?.Dispose();
        LocatorClient?.Dispose();
        ApiClient?.Dispose();
        WebPortalClient?.Dispose();
        AuthServerClient?.Dispose();

        if (App is not null)
        {
            await App.DisposeAsync();
        }
    }
}
