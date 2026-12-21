using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization.Metadata;
using Immediate.Handlers.Shared;
using Immediate.Validations.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;

#if USE_SHARED_LIBS
using System.Runtime.Loader;
#endif
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.Net.Http.Headers;
using Solace.Common;
using Solace.Common.Asp;
using Solace.Db;
using Solace.Db.Earth;
using Solace.Db.Playfab;
using Solace.EventBus.Client;
using Solace.ServiceDefaults;

[assembly: Behaviors(
    typeof(ValidationBehavior<,>)
)]
namespace Solace.AuthServer;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
#if USE_SHARED_LIBS
        AssemblyLoadContext.Default.Resolving += (context, assemblyName) =>
        {
            string sharedDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "shared_libs"));
            string assemblyPath = Path.Combine(sharedDir, $"{assemblyName.Name}.dll");

            if (File.Exists(assemblyPath))
            {
                return context.LoadFromAssemblyPath(assemblyPath);
            }

            return null;
        };
#endif

        if (HealthCheckProbe.TryRun(args, out var healthCheckExitCode))
        {
            return healthCheckExitCode;
        }

        await Program2.Run(args);
        return 0;
    }
}

#pragma warning disable MA0048 // File name must match type name
public static partial class AuthServerHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<HostedServiceHandle> StartAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (app, eventBus, exitCode) = await Program2.BuildAndInitializeAsync(args: null, options, cancellationToken);
        if (app is null || eventBus is null)
        {
            throw new InvalidOperationException($"AuthServer failed to initialize (exit code {exitCode}).");
        }

        await app.StartAsync(cancellationToken);
        return new HostedServiceHandle("AuthServer", app, onDisposed: () => eventBus.DisposeAsync());
    }
}

#pragma warning disable MA0048 // File name must match type name
internal sealed partial class Program2
#pragma warning restore MA0048 // File name must match type name
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<int> Run(string[] args)
    {
        var (app, eventBus, exitCode) = await BuildAndInitializeAsync(args, hostOptions: null);
        if (app is null || eventBus is null)
        {
            return exitCode;
        }

        await using (app)
        await using (eventBus)
        {
            await app.RunAsync();
        }

        return 0;
    }

    internal static async Task<(WebApplication? App, EventBusClient? EventBus, int ExitCode)> BuildAndInitializeAsync(
        string[]? args,
        SolaceServiceHostOptions? hostOptions,
        CancellationToken cancellationToken = default)
    {
        var builder = hostOptions is null
            ? WebApplication.CreateSlimBuilder(args ?? [])
            : WebApplication.CreateSlimBuilder(hostOptions.CreateWebApplicationOptions(typeof(AuthServerHost).Assembly.GetName().Name!, args));

        hostOptions?.ApplyTo(builder);

        if (!string.IsNullOrWhiteSpace(hostOptions?.DataProtectionKeysDirectory))
        {
            var keysDir = new DirectoryInfo(hostOptions.DataProtectionKeysDirectory);
            keysDir.Create();
            builder.Services.AddDataProtection()
                .PersistKeysToFileSystem(keysDir);
        }

        var earthDbConnectionString = builder.Configuration.GetConnectionString("EarthDb");

        Debug.Assert(earthDbConnectionString is not null);

        builder.Services.AddDbContextFactory<EarthDbContext>(options =>
            EarthDbContext.ConfigureBuilder(options, earthDbConnectionString));

        var playfabDbConnectionString = builder.Configuration.GetConnectionString("PlayfabDb");

        Debug.Assert(playfabDbConnectionString is not null);

        builder.Services.AddDbContextFactory<PlayfabDbContext>(options =>
            PlayfabDbContext.ConfigureBuilder(options, playfabDbConnectionString));

        builder.AddServiceDefaults();
        builder.WebHost.UseKestrelHttpsConfiguration();

        builder.Services.AddHttpClient();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAntiforgery();

        builder.Services.AddRazorComponents();

        builder.Services.AddSolaceAuthServerHandlers();

        builder.Services.AddSingleton<StartupDependencies>();
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().EventBus);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().StaticData);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().Secrets);

        builder.Services.AddSingleton<Features.PlayfabApi.Catalog.CatalogService>();
        builder.Services.AddSingleton<Features.PlayfabApi.Inventory.PlayfabReceiptService>();
        builder.Services.AddSingleton<Features.PlayfabApi.Skins.SkinPackService>();

        builder.Services.Configure<Features.Live.Login.AuthSettings>(builder.Configuration.GetSection("Authentication:Login"));
        builder.Services.Configure<Features.XboxLive.AuthSettings>(builder.Configuration.GetSection("Authentication:XboxLive"));
        builder.Services.Configure<Features.PlayfabApi.AuthSettings>(builder.Configuration.GetSection("Authentication:PlayfabApi"));
        builder.Services.Configure<Common.Asp.Oidc.OidcClientConfiguration>(builder.Configuration.GetSection("Oidc"));

        builder.Services.AddAuthentication(options =>
            {
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            })
            .AddCookie(options =>
            {
                options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
                options.SlidingExpiration = false;
            })
            .AddOpenIdConnect(options =>
            {
                var oidcConfig = builder.Configuration.GetSection("Oidc").Get<Common.Asp.Oidc.OidcClientConfiguration>();
                Debug.Assert(oidcConfig is not null);

                var webPortalEndpoint = builder.Configuration["PublicEndpoints:WebPortal"];
                if (string.IsNullOrEmpty(webPortalEndpoint))
                {
                    options.Authority = builder.Configuration["services:web-portal:http:0"]!;
                }
                else
                {
                    options.Authority = webPortalEndpoint;
                }

                Debug.Assert(options.Authority is not null);

                options.ClientId = oidcConfig.ClientId;
                options.ClientSecret = oidcConfig.ClientSecret;
                options.ResponseType = OpenIdConnectResponseType.Code;

                options.SignedOutRedirectUri = "/login.live.com/ppsecure/InlineConnect.srf";

                options.Scope.Add("openid");
                options.Scope.Add("email");
                options.Scope.Add("profile");

                options.ClaimActions.MapJsonKey("can_create_profile", "can_create_profile");

                options.MapInboundClaims = false;
                options.SaveTokens = false;
                options.GetClaimsFromUserInfoEndpoint = true;

                options.Events = new OpenIdConnectEvents
                {
                    OnTicketReceived = context =>
                    {
                        if (string.IsNullOrEmpty(context.ReturnUri) || context.ReturnUri is "/")
                        {
                            context.ReturnUri = "/login.live.com/ppsecure/InlineConnect.srf";
                        }

                        return Task.CompletedTask;
                    }
                };

                options.RequireHttpsMetadata = false;

                if (builder.Environment.IsDevelopment() || oidcConfig.AllowInsecure)
                {
#pragma warning disable MA0039 // Do not write your own certificate validation method
                    options.BackchannelHttpHandler = new HttpClientHandler
                    {
                        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
                    };
#pragma warning restore MA0039 // Do not write your own certificate validation method

                    options.CorrelationCookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
                    options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

                    options.NonceCookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
                    options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                }
            });

        builder.Services.AddAuthorization();

        builder.Services.AddCascadingAuthenticationState();

        builder.Services.AddHostedService<PlayfabDataSeeder>();
        builder.Services.AddHostedService<ChallengesDataSeeder>();

        builder.Services.AddHostedService<PlayfabDataReloader>();

        var app = builder.Build();

        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (hostOptions?.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        var programLogger = loggerFactory.CreateLogger(nameof(Program));

        var startupDeps = app.Services.GetRequiredService<StartupDependencies>();

        using (var scope = app.Services.CreateScope())
        {
            var earthDb = scope.ServiceProvider.GetRequiredService<EarthDbContext>();

            await earthDb.Database.MigrateAsyncWithLock(cancellationToken);

            var playfabDb = scope.ServiceProvider.GetRequiredService<PlayfabDbContext>();

            await playfabDb.Database.MigrateAsyncWithLock(cancellationToken);

            startupDeps.Secrets = await earthDb.GetOrInitializeSecretsAsync();
        }

        var eventBusConnectionString = builder.Configuration["services:event-bus:http:0"];
        Debug.Assert(eventBusConnectionString is not null);

        LogConnectingToEventBus(programLogger);
        EventBusClient eventBus;
        try
        {
            eventBus = await EventBusClient.ConnectAsync(eventBusConnectionString, programLogger);
        }
        catch (Exception exception)
        {
            LogConnectToEventBusError(programLogger, exception);
            await app.DisposeAsync();
            return (null, null, 3);
        }

        LogConnectedToEventBus(programLogger);

        LogLoadingStaticData(programLogger);
        StaticData.StaticDataProvider staticData;
        try
        {
            staticData = new(builder.Configuration["StaticDataPath"]!);
        }
        catch (StaticData.StaticDataException exception)
        {
            LogLoadStaticDataError(programLogger, exception);
            await eventBus.DisposeAsync();
            await app.DisposeAsync();
            return (null, null, 5);
        }

        LogLoadedStaticData(programLogger);

        startupDeps.EventBus = eventBus;
        startupDeps.StaticData = staticData;

        var forwardedHeadersOptions = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.All,
        };

        forwardedHeadersOptions.KnownIPNetworks.Clear();
        forwardedHeadersOptions.KnownProxies.Clear();

        app.UseForwardedHeaders(forwardedHeadersOptions);

        // app.UseHttpsRedirection();

        // Patched clients can send PlayFab title API requests to /<titleId>.playfabapi.com/<path>,
        // so rewrite them to the 20CA2.playfabapi.com route group.
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value;
            if (path is { Length: > 1 })
            {
                var end = path.IndexOf('/', 1);
                if (end < 0)
                {
                    end = path.Length;
                }

                var segment = path.AsSpan(1, end - 1);
                if (segment.EndsWith(".playfabapi.com", StringComparison.OrdinalIgnoreCase) &&
                    !segment.Equals("20CA2.playfabapi.com", StringComparison.OrdinalIgnoreCase))
                {
                    context.Request.Path = end < path.Length
                        ? $"/20CA2.playfabapi.com{path[end..]}"
                        : "/20CA2.playfabapi.com";
                }
            }

            await next();
        });

        app.UseStaticFiles(new StaticFileOptions()
        {
            OnPrepareResponse = static ctx =>
            {
                if (ctx.File.Name is "master_loc_contents.json")
                {
                    ctx.Context.Response.ContentType = "application/octet-stream";

                    var headers = ctx.Context.Response.Headers;

                    var now = ctx.Context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

                    headers[HeaderNames.CacheControl] = "max-age=86312";

                    headers[HeaderNames.Expires] = now.AddDays(1).ToString("R");

                    headers[HeaderNames.AccessControlAllowOrigin] = "*";
                    headers[HeaderNames.AccessControlExposeHeaders] = "x-ms-request-id,Server,x-ms-version,Content-Type,ETag,Last-Modified,x-ms-creation-time,Content-MD5,x-ms-lease-status,x-ms-lease-state,x-ms-blob-type,x-ms-server-encrypted,Accept-Ranges,x-ms-last-access-time,Content-Length,Date,Transfer-Encoding";

                    headers["x-ms-request-id"] = Guid.NewGuid().ToString();
                    headers["x-ms-version"] = "2025-11-05";
                    headers["x-ms-blob-type"] = "BlockBlob";
                    headers["x-ms-server-encrypted"] = "true";

                    headers["Content-MD5"] = "23BzFiCu2jx/FJOAo68/IA==";

                    var nowRfc = now.ToString("R");
                    headers["x-ms-creation-time"] = "Wed, 02 Oct 2024 17:03:16 GMT";
                    headers["x-ms-last-access-time"] = nowRfc;
                    headers["x-ms-lease-status"] = "unlocked";
                    headers["x-ms-lease-state"] = "available";
                }
            },
        });

        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();

        Features.Live.Login.DeviceAddCredential.MapEndpoint(app);
        Features.Live.Login.RST2.MapEndpoint(app);
        Features.Live.Login.OAuthToken.MapEndpoint(app);

        app.MapSolaceAuthServerEndpoints();

        app.MapRazorComponents<App>();

        app.MapGet("/login", (string? returnUrl) =>
            Results.Challenge(new AuthenticationProperties { RedirectUri = returnUrl ?? "/" }, [OpenIdConnectDefaults.AuthenticationScheme]));

        app.MapGet("/logout", (string? returnUrl) =>
            Results.SignOut(new AuthenticationProperties { RedirectUri = returnUrl },
                [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]));

        app.MapDefaultEndpoints();

        return (app, eventBus, 0);
    }

    internal sealed class StartupDependencies
    {
        public EventBusClient EventBus { get; set; } = null!;
        public StaticData.StaticDataProvider StaticData { get; set; } = null!;
        public Common.Asp.Auth.CryptoSecrets Secrets { get; set; } = null!;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to event bus")]
    private static partial void LogConnectingToEventBus(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Could not connect to event bus")]
    private static partial void LogConnectToEventBusError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to event bus")]
    private static partial void LogConnectedToEventBus(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loading static data")]
    private static partial void LogLoadingStaticData(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Failed to load static data")]
    private static partial void LogLoadStaticDataError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded static data")]
    private static partial void LogLoadedStaticData(ILogger logger);
}
