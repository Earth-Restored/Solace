using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MCEPatcher.Blazor;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.FluentUI.AspNetCore.Components;
using OpenIddict.Abstractions;
using Solace.Common;
using Solace.Common.Asp.Oidc;
using Solace.Db.Earth;
using Solace.Db.Playfab;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Solace.ServiceDefaults;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Roles;
using Solace.WebPortal.Components;
using Solace.WebPortal.Components.Account;
using Solace.WebPortal.Data;
using Solace.WebPortal.Features.Data;
using Solace.WebPortal.Features.Email;
using Solace.WebPortal.Features.Oidc;
using Solace.WebPortal.RateLimiting;
using Solace.WebPortal.SecurityHeaders;

namespace Solace.WebPortal;

#pragma warning disable MA0048 // File name must match type name
public static partial class WebPortalHost
#pragma warning restore MA0048 // File name must match type name
{
    private static readonly ConcurrentDictionary<string, DateTimeOffset> LocalAutoLoginTokens = new(StringComparer.Ordinal);

    public static string CreateLocalAdminAutoLoginToken(TimeSpan? lifetime = null)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in LocalAutoLoginTokens)
        {
            if (entry.Value <= now)
            {
                LocalAutoLoginTokens.TryRemove(entry.Key, out _);
            }
        }

        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToBase64String(tokenBytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

        LocalAutoLoginTokens[token] = now.Add(lifetime ?? TimeSpan.FromSeconds(60));
        return token;
    }

    internal static bool TryConsumeLocalAdminAutoLoginToken(string token)
        => LocalAutoLoginTokens.TryRemove(token, out var expiresAt) && expiresAt > DateTimeOffset.UtcNow;

    public static async Task<HostedServiceHandle> StartAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (app, eventBus, objectStore) = await Program.BuildAndInitializeAsync(args: null, options);
        if (app is null || eventBus is null || objectStore is null)
        {
            throw new InvalidOperationException("WebPortal failed to initialize.");
        }

        await app.StartAsync(cancellationToken);
        return new HostedServiceHandle("WebPortal", app, onDisposed: async () =>
        {
            await eventBus.DisposeAsync();
            await objectStore.DisposeAsync();
        });
    }
}

internal static partial class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (HealthCheckProbe.TryRun(args, out var healthCheckExitCode))
        {
            return healthCheckExitCode;
        }

        var (testEmailHandled, testEmailExitCode) = await EmailTestProbe.TryRunAsync(args);
        if (testEmailHandled)
        {
            return testEmailExitCode;
        }

        if (!Debugger.IsAttached)
        {
            AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
            {
                Console.Error.WriteLine($"Unhandled exception: {e.ExceptionObject}");

                try
                {
                    var logger = GlobalLoggerFactory.CreateLogger(nameof(Program));
                    LogUnhandledException(logger, e.ExceptionObject as Exception);
                }
                catch
                {
                    Console.Error.WriteLine($"Unhandled exception before logger initialization");
                }

                Console.Out.Flush();
                Console.Error.Flush();

                Environment.Exit(2);
            };
        }

        var (app, eventBus, objectStore) = await BuildAndInitializeAsync(args, hostOptions: null);
        if (app is null || eventBus is null || objectStore is null)
        {
            return 1;
        }

        await using (app)
        await using (eventBus)
        await using (objectStore)
        {
            await app.RunAsync();
        }

        return 0;
    }

    internal static async Task<(WebApplication? App, EventBusClient? EventBus, ObjectStoreClient? ObjectStore)> BuildAndInitializeAsync(
        string[]? args,
        SolaceServiceHostOptions? hostOptions)
    {
        var builder = hostOptions is null
            ? WebApplication.CreateBuilder(args ?? [])
            : WebApplication.CreateBuilder(hostOptions.CreateWebApplicationOptions(typeof(WebPortalHost).Assembly.GetName().Name!, args));

        if (hostOptions is not null)
        {
            builder.WebHost.UseStaticWebAssets();
        }

        hostOptions?.ApplyTo(builder);

        builder.Services.AddDataProtection()
            .SetApplicationName("Solace.WebPortal")
            .PersistKeysToDbContext<EarthDbContext>();

        builder.AddServiceDefaults();

        // Add services to the container.
        builder.Services.AddRazorComponents()
            .AddInteractiveWebAssemblyComponents()
            .AddAuthenticationStateSerialization(options =>
            {
                options.SerializeAllClaims = true;
            });

        builder.Services.AddFluentUIComponents();
        builder.Services.AddHttpClient();
        builder.Services.AddMcePatcher();

        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddScoped<IdentityRedirectManager>();

        builder.Services.AddAuthentication(options =>
            {
                options.DefaultScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddIdentityCookies();
        builder.Services.AddAuthorization();

        var appDbconnectionString = builder.Configuration.GetConnectionString("WebPortalDb") ?? (EF.IsDesignTime ? "Host=localhost;Database=dummy;" : throw new InvalidOperationException("Connection string 'WebPortalDb' not found."));
        var earthDbConnectionString = builder.Configuration.GetConnectionString("EarthDb") ?? (EF.IsDesignTime ? "Host=localhost;Database=dummy;" : throw new InvalidOperationException("Connection string 'EarthDb' not found."));
        var playfabDbConnectionString = builder.Configuration.GetConnectionString("PlayfabDb") ?? (EF.IsDesignTime ? "Host=localhost;Database=dummy;" : throw new InvalidOperationException("Connection string 'PlayfabDb' not found."));

        builder.Services.AddDbContextFactory<ApplicationDbContext>(options => options.UseNpgsql(appDbconnectionString));
        builder.Services.AddPooledDbContextFactory<EarthDbContext>(options => EarthDbContext.ConfigureBuilder(options, earthDbConnectionString));
        builder.Services.AddScoped(serviceProvider =>
        {
            var context = serviceProvider.GetRequiredService<IDbContextFactory<EarthDbContext>>().CreateDbContext();
            context.TimeProvider = serviceProvider.GetRequiredService<TimeProvider>();
            return context;
        });
        builder.Services.AddPooledDbContextFactory<PlayfabDbContext>(options => PlayfabDbContext.ConfigureBuilder(options, playfabDbConnectionString));
        builder.Services.AddScoped(serviceProvider =>
            serviceProvider.GetRequiredService<IDbContextFactory<PlayfabDbContext>>().CreateDbContext());
        builder.Services.AddDatabaseDeveloperPageExceptionFilter();

        var emailRegistration = builder.Services.AddSolaceEmail(builder.Configuration);

        builder.Services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.SignIn.RequireConfirmedAccount = emailRegistration.IsEnabled;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
                options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
            })
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();

        builder.Services.Configure<SecurityStampValidatorOptions>(options =>
        {
            options.ValidationInterval = TimeSpan.FromMinutes(1);
        });

        builder.Services.AddRateLimiter(AuthRateLimiting.Configure);

        builder.Services.AddAuthorization(options =>
        {
            options.AddPermissionPolicies();
        });

        builder.Services.AddSolaceWebPortalHandlers();

        builder.Services.Configure<PublicEndpointInfo>(builder.Configuration.GetSection("PublicEndpoints"));

        builder.Services.Configure<Solace.Common.Asp.Captcha.CaptchaConfiguration>(builder.Configuration.GetSection("Captcha"));

        var captchaProvider = builder.Configuration.GetValue("Captcha:Provider", Solace.Common.Asp.Captcha.CaptchaProvider.NoOp);

        switch (captchaProvider)
        {
            case Solace.Common.Asp.Captcha.CaptchaProvider.CloudflareTurnstile:
                builder.Services.AddHttpClient<Solace.Common.Asp.Captcha.ICaptchaValidator, Solace.Common.Asp.Captcha.CloudflareTurnstileValidator>();
                break;
            default:
                builder.Services.AddSingleton<Solace.Common.Asp.Captcha.ICaptchaValidator, Solace.Common.Asp.Captcha.NoOpCaptchaValidator>();
                break;
        }

        builder.Services.AddSingleton<StartupDependencies>();
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().EventBus);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().ObjectStore);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().StaticData);

        builder.Services.AddSingleton<Features.Buildplates.BuildplatePreviewGenerationSemaphore>();

        builder.Services.AddScoped<DataArchiveService>();

        builder.Services.AddMemoryCache();

        builder.Services.AddSingleton<Features.Catalog.CatalogResponseCacheService>();
        builder.Services.AddSingleton<Features.Catalog.GenoaResourcepackCacheService>();

        builder.Services.AddOpenIddict()
            .AddCore(options =>
            {
                options.UseEntityFrameworkCore()
                    .UseDbContext<ApplicationDbContext>();
            })
            .AddServer(options =>
            {
                var webPortalEndpoint = builder.Configuration["PublicEndpoints:WebPortal"];
                if (string.IsNullOrEmpty(webPortalEndpoint))
                {
                    options.SetIssuer(new Uri($"http://localhost:{builder.Configuration["PORT_SELF"]!}"));
                }
                else
                {
                    options.SetIssuer(new Uri(webPortalEndpoint));
                }

                options.SetAuthorizationEndpointUris("connect/authorize")
                    .SetEndSessionEndpointUris("connect/logout")
                    .SetTokenEndpointUris("connect/token")
                    .SetUserInfoEndpointUris("connect/userinfo");

                options.AllowAuthorizationCodeFlow()
                    .AllowRefreshTokenFlow();

                options.RegisterScopes(
                    OpenIddictConstants.Scopes.OpenId,
                    OpenIddictConstants.Scopes.Email,
                    OpenIddictConstants.Scopes.Profile,
                    OpenIddictConstants.Scopes.Roles);

                var aspNetCoreOptions = options.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableEndSessionEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableUserInfoEndpointPassthrough();

                // we use nginx, so no https
                aspNetCoreOptions.DisableTransportSecurityRequirement();

                if (builder.Environment.IsDevelopment())
                {
                    options.AddEphemeralEncryptionKey()
                        .AddEphemeralSigningKey();
                }
                else
                {
                    var oidcConfig = builder.Configuration.GetSection("Oidc").Get<OidcServerConfiguration>();
                    Debug.Assert(oidcConfig is not null);

                    var certKeyStorageFlags = OperatingSystem.IsWindows()
                        ? X509KeyStorageFlags.MachineKeySet
                        : X509KeyStorageFlags.EphemeralKeySet;

                    if (!string.IsNullOrEmpty(oidcConfig.EncryptionCertPath) && File.Exists(oidcConfig.EncryptionCertPath))
                    {
                        var encryptionCert = X509CertificateLoader.LoadPkcs12FromFile(
                            oidcConfig.EncryptionCertPath,
                            password: oidcConfig.EncryptionCertPassword,
                            keyStorageFlags: certKeyStorageFlags
                        );

                        options.AddEncryptionCertificate(encryptionCert);
                    }
                    else
                    {
                        Console.WriteLine("Warning: oidc encryption certificate not provided, using EphemeralEncryptionKey");
                        options.AddEphemeralEncryptionKey();
                    }

                    if (!string.IsNullOrEmpty(oidcConfig.SigningCertPath) && File.Exists(oidcConfig.SigningCertPath))
                    {
                        var signingCert = X509CertificateLoader.LoadPkcs12FromFile(
                            oidcConfig.SigningCertPath,
                            password: oidcConfig.SigningCertPassword,
                            keyStorageFlags: certKeyStorageFlags
                        );

                        options.AddSigningCertificate(signingCert);
                    }
                    else
                    {
                        Console.WriteLine("Warning: oidc signing certificate not provided, using EphemeralSigningKey");
                        options.AddEphemeralSigningKey();
                    }
                }
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.UseAspNetCore();
            });

        builder.Services.AddHostedService<SeedClientWorker>();

        var app = builder.Build();

        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (hostOptions?.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        var programLogger = loggerFactory.CreateLogger(nameof(Program));

        if (captchaProvider is Solace.Common.Asp.Captcha.CaptchaProvider.NoOp)
        {
            LogUsingNoOpCaptchaProvider(programLogger);
        }

        if (emailRegistration.ValidationError is not null)
        {
            LogInvalidEmailConfiguration(programLogger, emailRegistration.DisplayConfiguredProvider, emailRegistration.ValidationError);
        }
        else if (!emailRegistration.IsEnabled)
        {
            LogUsingNoOpEmailProvider(programLogger);
        }
        else
        {
            LogEmailProviderEnabled(programLogger, emailRegistration.EffectiveProvider);
        }

        var forwardedHeadersOptions = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        };

        forwardedHeadersOptions.KnownIPNetworks.Clear();
        forwardedHeadersOptions.KnownProxies.Clear();

        app.UseForwardedHeaders(forwardedHeadersOptions);

        var authServerEndpoint = builder.Configuration["PublicEndpoints:AuthServer"];
        if (string.IsNullOrEmpty(authServerEndpoint))
        {
            authServerEndpoint = builder.Configuration["services:auth-server:http:0"];
        }

        app.UseSecurityHeaders(authServerEndpoint, app.Environment.IsDevelopment());

        app.UseRateLimiter();

        // Configure the HTTP request pipeline.
        if (app.Environment.IsDevelopment())
        {
            app.UseMigrationsEndPoint();
        }
        else
        {
            app.UseExceptionHandler("/Error", createScopeForErrors: true);
            // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
            app.UseHsts();
        }

        app.UseWhen(
            context => !context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase),
            appBuilder => appBuilder.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true)
        );

        app.UseAntiforgery();
        app.UseApiCsrfProtection();

        app.MapStaticAssets();
        app.MapRazorComponents<App>()
            .AddInteractiveWebAssemblyRenderMode()
            .AddAdditionalAssemblies(typeof(Client._Imports).Assembly);

        app.MapDefaultEndpoints();

        app.MapSolaceWebPortalEndpoints();

        // Add additional endpoints required by the Identity /Account Razor components.
        app.MapAdditionalIdentityEndpoints();

        if (hostOptions is not null)
        {
            app.MapGet("/Account/LocalAutoLogin", async (
                HttpContext httpContext,
                string? token,
                UserManager<ApplicationUser> userManager,
                SignInManager<ApplicationUser> signInManager) =>
            {
                var remoteIp = httpContext.Connection.RemoteIpAddress;
                if (remoteIp is null || !IPAddress.IsLoopback(remoteIp))
                {
                    return Results.NotFound();
                }

                if (string.IsNullOrWhiteSpace(token) || !WebPortalHost.TryConsumeLocalAdminAutoLoginToken(token))
                {
                    return Results.Redirect("/Account/Login");
                }

                var adminUser = await userManager.FindByEmailAsync("admin@solace.com");
                if (adminUser is null)
                {
                    return Results.Redirect("/Account/Login");
                }

                await signInManager.SignInAsync(adminUser, isPersistent: true);
                return Results.Redirect("/");
            });
        }

        app.MapOidcEndpoints();

        var startupDeps = app.Services.GetRequiredService<StartupDependencies>();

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
            return (null, null, null);
        }

        LogConnectedToEventBus(programLogger);

        var objectStoreConnectionString = builder.Configuration["services:object-store:http:0"];
        Debug.Assert(objectStoreConnectionString is not null);

        LogConnectingToObjectStore(programLogger);
        ObjectStoreClient objectStore;
        try
        {
            objectStore = await ObjectStoreClient.ConnectAsync(objectStoreConnectionString, programLogger);
        }
        catch (Exception exception)
        {
            LogConnectToObjectStoreError(programLogger, exception);
            await eventBus.DisposeAsync();
            await app.DisposeAsync();
            return (null, null, null);
        }

        LogConnectedToObjectStore(programLogger);

        LogLoadingStaticData(programLogger);
        StaticData.StaticDataProvider staticData;
        try
        {
            staticData = new StaticData.StaticDataProvider(builder.Configuration["StaticDataPath"]!);
        }
        catch (StaticData.StaticDataException exception)
        {
            LogLoadStaticDataError(programLogger, exception);
            await eventBus.DisposeAsync();
            await objectStore.DisposeAsync();
            await app.DisposeAsync();
            return (null, null, null);
        }

        LogLoadedStaticData(programLogger);

        startupDeps.EventBus = eventBus;
        startupDeps.ObjectStore = objectStore;
        startupDeps.StaticData = staticData;

        await app.Services.GetRequiredService<Features.Catalog.GenoaResourcepackCacheService>().InitializeAsync(eventBus);

        using (var scope = app.Services.CreateScope())
        {
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await EnsureBuiltInRolesAsync(roleManager, userManager);

            await EnsureOwnerAccountExists(
                userManager,
                builder.Configuration["InitialAdminPassword"],
                builder.Configuration["AdminAccountPassword"],
                programLogger);
        }

        return (app, eventBus, objectStore);
    }

    private static async Task EnsureBuiltInRolesAsync(RoleManager<ApplicationRole> roleManager, UserManager<ApplicationUser> userManager)
    {
        var everyoneRole = await roleManager.FindByNameAsync(RoleConstants.Default);

        if (everyoneRole is null)
        {
            everyoneRole = new ApplicationRole
            {
                Name = RoleConstants.Default,
                Position = int.MaxValue - 10,
                Color = "#99AAB5",
                IsBuiltIn = true
            };
            await roleManager.CreateAsync(everyoneRole);
            await roleManager.AddClaimAsync(everyoneRole, new Claim("Permission", Permissions.CreateProfile));
        }

        await AssignRoleToAllUsersAsync(userManager, RoleConstants.Default);

        var ownerRole = await roleManager.FindByNameAsync(RoleConstants.Owner);

        if (ownerRole is null)
        {
            ownerRole = new ApplicationRole
            {
                Name = RoleConstants.Owner,
                Position = 0,
                Color = "#FF0000",
                IsBuiltIn = true
            };
            await roleManager.CreateAsync(ownerRole);
        }

        // Sync Permissions
        var currentClaims = await roleManager.GetClaimsAsync(ownerRole);
        var currentPermissionValues = currentClaims
            .Where(c => c.Type == "Permission")
            .Select(c => c.Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var permission in Permissions.All)
        {
            if (!currentPermissionValues.Contains(permission))
            {
                // Add the missing permission
                await roleManager.AddClaimAsync(ownerRole, new Claim("Permission", permission));
            }
        }

        // Remove permissions from the Owner that no longer exist in the code
        foreach (var claim in currentClaims.Where(static claim => claim.Type is "Permission"))
        {
            if (!Permissions.All.Contains(claim.Value, StringComparer.Ordinal))
            {
                await roleManager.RemoveClaimAsync(ownerRole, claim);
            }
        }
    }

    private static async Task AssignRoleToAllUsersAsync(UserManager<ApplicationUser> userManager, string roleName)
    {
        // todo: optimize
        var users = await userManager.Users.ToListAsync();

        foreach (var user in users)
        {
            if (!await userManager.IsInRoleAsync(user, roleName))
            {
                await userManager.AddToRoleAsync(user, roleName);
            }
        }
    }

    private static async Task EnsureOwnerAccountExists(UserManager<ApplicationUser> userManager, string? initialPassword, string? resetPassword, ILogger logger)
    {
        const string OwnerEmail = "admin@solace.com";
        var ownerUser = await userManager.FindByEmailAsync(OwnerEmail);

        if (ownerUser is null)
        {
            var wasGenerated = string.IsNullOrWhiteSpace(resetPassword) && string.IsNullOrWhiteSpace(initialPassword);
            var passwordToUse = !string.IsNullOrWhiteSpace(resetPassword)
                ? resetPassword
                : !string.IsNullOrWhiteSpace(initialPassword)
                    ? initialPassword
                    : GenerateSecurePassword(32);

            ownerUser = new ApplicationUser
            {
                UserName = OwnerEmail,
                Email = OwnerEmail,
                EmailConfirmed = true,
            };

            var createResult = await userManager.CreateAsync(ownerUser, passwordToUse);

            if (createResult.Succeeded)
            {
                await userManager.AddToRoleAsync(ownerUser, RoleConstants.Owner);

#pragma warning disable CA1848 // Use the LoggerMessage delegates
                logger.LogWarning("==================================================");
                logger.LogWarning("SETUP: Initial owner account created!");
                logger.LogWarning("Email: {Email}", OwnerEmail);
                if (wasGenerated)
                {
                    logger.LogWarning("Password: {Password}", passwordToUse);
                    logger.LogWarning("PLEASE CHANGE THIS PASSWORD IMMEDIATELY AFTER LOGGING IN.");
                }
                else
                {
                    logger.LogWarning("Password: (configured via environment)");
                }

                logger.LogWarning("==================================================");
            }
            else
            {
                var errors = string.Join(", ", createResult.Errors.Select(e => e.Description));
                logger.LogError("Failed to create initial owner user: {Errors}", errors);
            }
        }
        else if (!string.IsNullOrWhiteSpace(resetPassword))
        {
            if (await userManager.HasPasswordAsync(ownerUser))
            {
                await userManager.RemovePasswordAsync(ownerUser);
            }

            var updateResult = await userManager.AddPasswordAsync(ownerUser, resetPassword);

            if (updateResult.Succeeded)
            {
                await userManager.SetTwoFactorEnabledAsync(ownerUser, false);
                await userManager.RemoveAuthenticationTokenAsync(ownerUser, "[AspNetUserStore]", "AuthenticatorKey");
                await userManager.RemoveAuthenticationTokenAsync(ownerUser, "[AspNetUserStore]", "RecoveryCodes");

                var passkeys = await userManager.GetPasskeysAsync(ownerUser);
                foreach (var passkey in passkeys)
                {
                    await userManager.RemovePasskeyAsync(ownerUser, passkey.CredentialId);
                }

                logger.LogWarning("==================================================");
                logger.LogWarning("Initial owner account password updated!");
                logger.LogWarning("Email: {Email}", OwnerEmail);
                logger.LogWarning("Two-factor authentication (TOTP) and passkeys ({PasskeyCount}) removed.", passkeys.Count);
                logger.LogWarning("==================================================");
            }
            else
            {
                var errors = string.Join(", ", updateResult.Errors.Select(e => e.Description));
                logger.LogError("Failed to update initial owner user password: {Errors}", errors);
#pragma warning restore CA1848 // Use the LoggerMessage delegates
            }
        }
    }

    private static string GenerateSecurePassword(int length)
    {
        const string validChars = "ABCDEFGHJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789!@#$%^&*()_-+=";
        var randomBytes = new byte[length];

        RandomNumberGenerator.Fill(randomBytes);

        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = validChars[randomBytes[i] % validChars.Length];
        }

        return new string(chars);
    }

    internal sealed class StartupDependencies
    {
        public EventBusClient EventBus { get; set; } = null!;
        public ObjectStoreClient ObjectStore { get; set; } = null!;
        public StaticData.StaticDataProvider StaticData { get; set; } = null!;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Using NoOp captcha provider")]
    private static partial void LogUsingNoOpCaptchaProvider(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Email provider '{Provider}' configuration is invalid ({Error}); falling back to NoOp (email disabled)")]
    private static partial void LogInvalidEmailConfiguration(ILogger logger, string Provider, string Error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Email sending is disabled (using NoOp provider); account email confirmation is not required")]
    private static partial void LogUsingNoOpEmailProvider(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Email sending enabled using provider '{Provider}'")]
    private static partial void LogEmailProviderEnabled(ILogger logger, EmailProvider Provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to event bus")]
    private static partial void LogConnectingToEventBus(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Could not connect to event bus")]
    private static partial void LogConnectToEventBusError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to event bus")]
    private static partial void LogConnectedToEventBus(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to object store")]
    private static partial void LogConnectingToObjectStore(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Could not connect to object store")]
    private static partial void LogConnectToObjectStoreError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to object store")]
    private static partial void LogConnectedToObjectStore(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loading static data")]
    private static partial void LogLoadingStaticData(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Failed to load static data")]
    private static partial void LogLoadStaticDataError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded static data")]
    private static partial void LogLoadedStaticData(ILogger logger);
}