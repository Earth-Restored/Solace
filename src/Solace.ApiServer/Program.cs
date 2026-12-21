using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.BuildplateImporter;
using Solace.Common;
using Solace.Db.Earth;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Solace.StaticData;
using Microsoft.AspNetCore.Authentication;
using Asp.Versioning;
using Solace.ApiServer.Authentication;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Solace.Common.Asp;
using Solace.Db;
using Solace.Db.Playfab;
using Solace.ServiceDefaults;
#if USE_SHARED_LIBS
using System.Runtime.Loader;
#endif

namespace Solace.ApiServer;

internal static class Program
{
    private static Task<int> Main(string[] args)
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
            return Task.FromResult(healthCheckExitCode);
        }

        return App.RunAsync(args);
    }
}

#pragma warning disable MA0048 // File name must match type name
public static partial class ApiServerHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<HostedServiceHandle> StartAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (app, eventBus, objectStore, exitCode) = await App.BuildAndInitializeAsync(args: null, options, cancellationToken);
        if (app is null || eventBus is null || objectStore is null)
        {
            throw new InvalidOperationException($"ApiServer failed to initialize (exit code {exitCode}).");
        }

        await app.StartAsync(cancellationToken);
        return new HostedServiceHandle("ApiServer", app, onDisposed: async () =>
        {
            await eventBus.DisposeAsync();
            await objectStore.DisposeAsync();
        });
    }
}

#pragma warning disable MA0048 // File name must match type name
internal static partial class App
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<int> RunAsync(string[] args)
    {
        // Environment.CurrentDirectory = AppDomain.CurrentDomain.BaseDirectory;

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

        var (app, eventBus, objectStore, exitCode) = await BuildAndInitializeAsync(args, hostOptions: null);
        if (app is null || eventBus is null || objectStore is null)
        {
            return exitCode;
        }

        await using (app)
        await using (eventBus)
        await using (objectStore)
        {
            await app.RunAsync();
        }

        return 0;
    }

    internal static async Task<(WebApplication? App, EventBusClient? EventBus, ObjectStoreClient? ObjectStore, int ExitCode)> BuildAndInitializeAsync(
        string[]? args,
        SolaceServiceHostOptions? hostOptions,
        CancellationToken cancellationToken = default)
    {
        var builder = hostOptions is null
            ? WebApplication.CreateBuilder(args ?? [])
            : WebApplication.CreateBuilder(hostOptions.CreateWebApplicationOptions(typeof(ApiServerHost).Assembly.GetName().Name!, args));

        hostOptions?.ApplyTo(builder);

        if (!string.IsNullOrWhiteSpace(hostOptions?.DataProtectionKeysDirectory))
        {
            var keysDir = new DirectoryInfo(hostOptions.DataProtectionKeysDirectory);
            keysDir.Create();
            builder.Services.AddDataProtection()
                .PersistKeysToFileSystem(keysDir);
        }

        builder.AddServiceDefaults();

        var isEFTooling = EF.IsDesignTime;

        var earthDbConnectionString = builder.Configuration.GetConnectionString("EarthDb");

        if (isEFTooling)
        {
            earthDbConnectionString ??= "Host=localhost;Database=dummy;";
        }

        Debug.Assert(earthDbConnectionString is not null);

        var playfabDbConnectionString = builder.Configuration.GetConnectionString("PlayfabDb");

        if (isEFTooling)
        {
            playfabDbConnectionString ??= "Host=localhost;Database=dummy;";
        }

        Debug.Assert(playfabDbConnectionString is not null);

        builder.Services.AddSingleton<StartupDependencies>();
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().EventBus);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().ObjectStore);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().StaticData);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().Secrets);
        builder.Services.AddSingleton<TappablesManager>();
        builder.Services.AddSingleton<BuildplateInstancesManager>();
        builder.Services.AddSingleton<BuildplateInstanceRequestHandler>();
        builder.Services.AddSingleton<SeasonService>();
        builder.Services.AddSingleton<ChallengeService>();
        builder.Services.AddSingleton<ResourcePackService>();

        builder.Services.AddMemoryCache();

        builder.Services.AddSingleton<CatalogResponseCacheService>();

        builder.Services.AddControllers()
            .AddApplicationPart(typeof(ApiServerHost).Assembly)
            .ConfigureApplicationPartManager(manager =>
            {
                manager.FeatureProviders.Add(new InternalControllerFeatureProvider());
            });

        builder.Services.AddResponseCompression(options =>
        {
            options.Providers.Add<GzipCompressionProvider>();
        });

        builder.Services.AddResponseCaching();

        builder.Services.AddApiVersioning(config =>
        {
            config.DefaultApiVersion = new ApiVersion(1, 1);
            config.ReportApiVersions = true;
            config.ApiVersionReader = new UrlSegmentApiVersionReader();
        })
        .AddMvc();

        builder.Services.AddAuthentication("GenoaAuth")
            .AddScheme<AuthenticationSchemeOptions, GenoaAuthenticationHandler>("GenoaAuth", null);

        builder.Services.AddDbContextFactory<EarthDbContext>(options =>
            EarthDbContext.ConfigureBuilder(options, earthDbConnectionString));

        builder.Services.AddDbContextFactory<PlayfabDbContext>(options =>
            PlayfabDbContext.ConfigureBuilder(options, playfabDbConnectionString));

        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
        });

        var app = builder.Build();

        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (hostOptions?.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        var programLogger = loggerFactory.CreateLogger(nameof(Program));

        if (builder.Configuration.GetValue<bool>("Authentication:LocalLoginOnly"))
        {
            LogLocalAccountOnlyEnabled(programLogger);
        }
        else
        {
            LogLocalAccountOnlyDisabled(programLogger);
        }

        var forwardedHeadersOptions = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        };

        forwardedHeadersOptions.KnownIPNetworks.Clear();
        forwardedHeadersOptions.KnownProxies.Clear();

        app.UseForwardedHeaders(forwardedHeadersOptions);

        app.Use(async (context, next) =>
        {
            var timeProvider = context.RequestServices.GetRequiredService<TimeProvider>();
            context.Items.Add(RequestExtensions.TimestampKey, timeProvider.GetUtcNow());
            await next();
        });

        app.UseRouting();

        app.UseAuthentication();
        app.UseAuthorization();

        app.UseResponseCaching();
        app.UseResponseCompression();

        app.MapControllers();

        app.MapDefaultEndpoints();

        // init stuff that requires logger but needs to be injected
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
            return (null, null, null, 3);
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
            return (null, null, null, 4);
        }

        LogConnectedToObjectStore(programLogger);

        LogLoadingStaticData(programLogger);
        StaticDataProvider staticData;
        try
        {
            staticData = new StaticDataProvider(builder.Configuration["StaticDataPath"]!);
        }
        catch (StaticDataException exception)
        {
            LogLoadStaticDataError(programLogger, exception);
            await eventBus.DisposeAsync();
            await objectStore.DisposeAsync();
            await app.DisposeAsync();
            return (null, null, null, 5);
        }

        LogLoadedStaticData(programLogger);

        startupDeps.EventBus = eventBus;
        startupDeps.ObjectStore = objectStore;
        startupDeps.StaticData = staticData;

        using (var scope = app.Services.CreateScope())
        {
            var earthDb = scope.ServiceProvider.GetRequiredService<EarthDbContext>();

            await earthDb.Database.MigrateAsyncWithLock(cancellationToken);

            var playfabDb = scope.ServiceProvider.GetRequiredService<PlayfabDbContext>();

            await playfabDb.Database.MigrateAsyncWithLock(cancellationToken);

            startupDeps.Secrets = await earthDb.GetOrInitializeSecretsAsync();

            var fixUpBuildplates = builder.Configuration.GetValue<bool>("FixUpBuildplatesOnImport", false);
            var timeProvider = scope.ServiceProvider.GetRequiredService<TimeProvider>();

            await ImportStoreBuildplates(earthDb, eventBus, objectStore, staticData, fixUpBuildplates, timeProvider, programLogger, cancellationToken);
            await ImportLevelBuildplates(earthDb, eventBus, objectStore, staticData, fixUpBuildplates, timeProvider, programLogger, cancellationToken);
        }

        // init stuff that needs async initialization
        await app.Services.GetRequiredService<TappablesManager>().InitializeAsync(eventBus);
        await app.Services.GetRequiredService<BuildplateInstancesManager>().InitializeAsync(eventBus);
        await app.Services.GetRequiredService<BuildplateInstanceRequestHandler>().InitializeAsync(eventBus);
        await app.Services.GetRequiredService<SeasonService>().InitializeAsync(eventBus);
        await app.Services.GetRequiredService<ChallengeService>().InitializeAsync(eventBus);
        await app.Services.GetRequiredService<ResourcePackService>().InitializeAsync(eventBus);

        return (app, eventBus, objectStore, 0);
    }

    private static async Task ImportStoreBuildplates(EarthDbContext earthDbContext, EventBusClient eventBus, ObjectStoreClient objectStore, StaticDataProvider staticData, bool fixUpBuildplates, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken = default)
    {
        LogImportingTemplates(logger, "store");

        await using var importer = new Importer(earthDbContext, eventBus, objectStore, logger, timeProvider)
        {
            OwnsEarthDb = false,
            OwnsEventBusClient = false,
            OwnsObjectStoreClient = false,
        };

        foreach (var staticBuildplate in staticData.Buildplates.StoreBuildplates)
        {
            var existingBuildplate = await earthDbContext.TemplateBuildplates
                .AsTracking()
                .Where(buildplate => buildplate.Id == staticBuildplate.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (existingBuildplate is not null)
            {
                LogTemplateAlreadyExists(logger, "store", staticBuildplate.Id);

                if (await objectStore.ExistsAsync(existingBuildplate.ServerDataObjectId, cancellationToken) && await objectStore.ExistsAsync(existingBuildplate.PreviewObjectId, cancellationToken))
                {
                    continue;
                }

                earthDbContext.Remove(existingBuildplate);
                await earthDbContext.SaveChangesAsync(cancellationToken);
            }

            try
            {
                LogImportingTemplate(logger, "store", staticBuildplate.Id);

                var name = "unknown buildplate";
                var buildplatePlayfabItem = staticData.Playfab.Items.Values.FirstOrDefault(item => item.Data is Playfab.Item.BuildplateData bpData && bpData.Id == staticBuildplate.Id);
                if (buildplatePlayfabItem is not null)
                {
                    name = buildplatePlayfabItem.Title;
                }

                await using (var buidplateData = staticBuildplate.OpenRead())
                {
                    await importer.ImportTemplateAsync(staticBuildplate.Id, $"[STORE] {name}", buidplateData, fixUpBuildplates, cancellationToken);
                }
            }
            catch (Exception exception)
            {
                LogFailedToImportTemplate(logger, exception, "store", staticBuildplate.Id);
            }
        }

        LogImportedTemplates(logger, "store");
    }

    private static async Task ImportLevelBuildplates(EarthDbContext earthDbContext, EventBusClient eventBus, ObjectStoreClient objectStore, StaticDataProvider staticData, bool fixUpBuildplates, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken = default)
    {
        LogImportingTemplates(logger, "level");

        await using var importer = new Importer(earthDbContext, eventBus, objectStore, logger, timeProvider)
        {
            OwnsEarthDb = false,
            OwnsEventBusClient = false,
            OwnsObjectStoreClient = false,
        };

        var order = 1000;

        foreach (var (staticBuildplate, buildplateInfo) in staticData.Buildplates.LevelBuildplates
            .Select(buildplate => (Buildplate: buildplate, Info: buildplate.GetInfo()))
            .OrderBy(item => item.Info.RequiredLevel ?? 1))
        {
            var existingBuildplate = await earthDbContext.TemplateBuildplates
                .AsTracking()
                .Where(buildplate => buildplate.Id == staticBuildplate.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (existingBuildplate is not null)
            {
                LogTemplateAlreadyExists(logger, "level", staticBuildplate.Id);

                if (await objectStore.ExistsAsync(existingBuildplate.ServerDataObjectId, cancellationToken) && await objectStore.ExistsAsync(existingBuildplate.PreviewObjectId, cancellationToken))
                {
                    continue;
                }

                earthDbContext.Remove(existingBuildplate);
                await earthDbContext.SaveChangesAsync(cancellationToken);
            }

            try
            {
                LogImportingTemplate(logger, "level", staticBuildplate.Id);

                await using (var buidplateData = staticBuildplate.OpenRead())
                {
                    var template = await importer.ImportTemplateAsync(staticBuildplate.Id, $"[LEVEL] {buildplateInfo.Name}", buidplateData, fixUpBuildplates, cancellationToken);

                    if (template is null)
                    {
                        continue;
                    }

                    template.RequiredLevel = buildplateInfo.RequiredLevel;
                    template.Order = order++;

                    await earthDbContext.SaveChangesAsync(cancellationToken);
                }
            }
            catch (Exception exception)
            {
                LogFailedToImportTemplate(logger, exception, "level", staticBuildplate.Id);
            }
        }

        LogImportedTemplates(logger, "level");
    }

    internal sealed class StartupDependencies
    {
        public EventBusClient EventBus { get; set; } = null!;
        public ObjectStoreClient ObjectStore { get; set; } = null!;
        public StaticDataProvider StaticData { get; set; } = null!;
        public Common.Asp.Auth.CryptoSecrets Secrets { get; set; } = null!;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Local account only login enabled, Microsoft accounts will not work")]
    private static partial void LogLocalAccountOnlyEnabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Local account only login disabled, account credentials cannot be verified")]
    private static partial void LogLocalAccountOnlyDisabled(ILogger logger);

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Importing {TemplateType} buildplates")]
    private static partial void LogImportingTemplates(ILogger logger, string TemplateType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{TemplateType} buildplate {BuildplateId} already exists")]
    private static partial void LogTemplateAlreadyExists(ILogger logger, string TemplateType, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Importing {TemplateType} buildplate {BuildplateId}")]
    private static partial void LogImportingTemplate(ILogger logger, string TemplateType, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to import {TemplateType} buidplate {BuildplateId}")]
    private static partial void LogFailedToImportTemplate(ILogger logger, Exception exception, string TemplateType, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Imported {TemplateType} buildplates")]
    private static partial void LogImportedTemplates(ILogger logger, string TemplateType);
}

