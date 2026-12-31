using Npgsql;
using System.Diagnostics;
using System.Text.Json;
using Solace.EventBus.Client;
using Solace.StaticData;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Solace.Common;
using Microsoft.Extensions.DependencyInjection;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Solace.ServiceDefaults;

namespace Solace.TileRenderer;

#pragma warning disable MA0048 // File name must match type name
public static partial class TileRendererHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<HostedServiceHandle> StartAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (app, eventBusClient, exitCode) = await Program.BuildAndInitializeAsync(args: null, options, cancellationToken);
        if (app is null || eventBusClient is null)
        {
            throw new InvalidOperationException($"TileRenderer failed to initialize (exit code {exitCode}).");
        }

        await app.StartAsync(cancellationToken);
        return new HostedServiceHandle("TileRenderer", app, onDisposed: () => eventBusClient.DisposeAsync());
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

        var (app, eventBusClient, exitCode) = await BuildAndInitializeAsync(args, hostOptions: null);
        if (app is null || eventBusClient is null)
        {
            return exitCode;
        }

        await using (app)
        await using (eventBusClient)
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
            : WebApplication.CreateSlimBuilder(hostOptions.CreateWebApplicationOptions(typeof(TileRendererHost).Assembly.GetName().Name!, args));

        hostOptions?.ApplyTo(builder);

        builder.AddServiceDefaults();
        builder.WebHost.UseKestrelHttpsConfiguration();

        builder.Services.AddSingleton<StartupDependencies>();
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().EventBus);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().StaticData);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().TileDataSource);
        builder.Services.AddHostedService<EventBusTileRenderer>();

        var app = builder.Build();

        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (hostOptions?.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        var programLogger = loggerFactory.CreateLogger(nameof(Program));

        app.MapDefaultEndpoints();

        ITileDataSource tileDataSource;
        if (!string.IsNullOrWhiteSpace(builder.Configuration["TileSource:TileJsonUrl"]))
        {
            LogGettingTileSourceInfo(programLogger);

            var infoUrl = builder.Configuration["TileSource:TileJsonUrl"];
            Debug.Assert(infoUrl is not null);

            if (!TileSourceValidation.TryValidateTileJsonUrl(infoUrl, out var infoUri, out var infoUrlError) || infoUri is null)
            {
                LogInvalidTileSourceUrl(programLogger, infoUrlError ?? "Invalid TileJsonUrl.");
                await app.DisposeAsync();
                return (null, null, 3);
            }

            var httpClient = new HttpClient();
            HttpResponseMessage response;
            try
            {
                response = await httpClient.GetAsync(infoUri, cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                LogCouldNotConnectToTileSource(programLogger, exception);
                httpClient.Dispose();
                await app.DisposeAsync();
                return (null, null, 3);
            }

            if (!response.IsSuccessStatusCode)
            {
                LogCouldNotGetTileSourceInfo(programLogger, response.StatusCode);
                httpClient.Dispose();
                await app.DisposeAsync();
                return (null, null, 4);
            }

            var tilesResponse = await JsonSerializer.DeserializeAsync(await response.Content.ReadAsStreamAsync(cancellationToken), AppJsonContext.Default.TilesResponse, cancellationToken);

            int maxZoom;
            if (tilesResponse is null or { MaxZoom: null, })
            {
                maxZoom = 14;
                LogMissingMaxZoom(programLogger, maxZoom);
            }
            else
            {
                maxZoom = tilesResponse.MaxZoom.Value;
            }

            if (tilesResponse is null or { TileUrls.IsDefaultOrEmpty: true, })
            {
                LogNoTileUrl(programLogger);
                httpClient.Dispose();
                await app.DisposeAsync();
                return (null, null, 5);
            }

            var tileSourceUrl = tilesResponse.TileUrls.First();

            if (!TileSourceValidation.TryValidateTileTemplateUrl(tileSourceUrl, infoUri, out var tileSourceUrlFormat, out var tileUrlError) || tileSourceUrlFormat is null)
            {
                LogInvalidTileSourceUrl(programLogger, tileUrlError ?? "Invalid tile URL.");
                httpClient.Dispose();
                await app.DisposeAsync();
                return (null, null, 5);
            }

            tileDataSource = new OpenMapTilesDataSource(tileSourceUrlFormat, maxZoom, httpClient);

            LogUsingTileUrl(programLogger, tileSourceUrl, maxZoom);
        }
        else if (!string.IsNullOrWhiteSpace(builder.Configuration["TileSource:TileDatabaseConnectionString"]))
        {
            LogConnectingToTileDatabase(programLogger);

            var tileDatabaseConnectionString = builder.Configuration["TileSource:TileDatabaseConnectionString"];

            Debug.Assert(tileDatabaseConnectionString is not null);

            try
            {
                tileDataSource = new DatabaseTileDataSource(NpgsqlDataSource.Create(tileDatabaseConnectionString));
            }
            catch (Exception exception)
            {
                LogCouldNotConnectToTileDatabase(programLogger, exception);

                if (exception is ArgumentException && programLogger.IsEnabled(LogLevel.Information))
                {
                    var redactedConnectionString = TileSourceValidation.RedactConnectionString(tileDatabaseConnectionString);
                    LogTileDatabaseConnectionStringFormatInvalid(programLogger, redactedConnectionString);
                }

                await app.DisposeAsync();
                return (null, null, 6);
            }

            LogConnectedToTileDatabase(programLogger);
        }
        else
        {
            LogNoTileDataSourceProvided(programLogger);
            await app.DisposeAsync();
            return (null, null, 7);
        }

        LogLoadingStaticData(programLogger);
        StaticData.StaticDataProvider staticData;
        try
        {
            staticData = new StaticData.StaticDataProvider(builder.Configuration["StaticDataPath"]!);
        }
        catch (StaticDataException exception)
        {
            LogLoadStaticDataError(programLogger, exception);
            await app.DisposeAsync();
            return (null, null, 8);
        }

        LogLoadedStaticData(programLogger);

        var eventBusConnectionString = builder.Configuration["services:event-bus:http:0"];
        Debug.Assert(eventBusConnectionString is not null);

        LogConnectingToEventBus(programLogger);
        EventBusClient eventBusClient;
        try
        {
            eventBusClient = await EventBusClient.ConnectAsync(eventBusConnectionString, programLogger);
        }
        catch (Exception exception)
        {
            LogConnectToEventBusError(programLogger, exception);
            await app.DisposeAsync();
            return (null, null, 9);
        }

        LogConnectedToEventBus(programLogger);

        // init stuff that requires logger but needs to be injected
        var startupDeps = app.Services.GetRequiredService<StartupDependencies>();
        startupDeps.TileDataSource = tileDataSource;
        startupDeps.StaticData = staticData;
        startupDeps.EventBus = eventBusClient;

        return (app, eventBusClient, 0);
    }

    internal sealed class StartupDependencies
    {
        public EventBusClient EventBus { get; set; } = null!;
        public StaticData.StaticDataProvider StaticData { get; set; } = null!;
        public ITileDataSource TileDataSource { get; set; } = null!;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Getting tile source info")]
    private static partial void LogGettingTileSourceInfo(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Invalid tile source URL: {Reason}")]
    private static partial void LogInvalidTileSourceUrl(ILogger logger, string Reason);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Could not connect to tile source")]
    private static partial void LogCouldNotConnectToTileSource(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Could not get tile source info, response status code: {StatusCode}")]
    private static partial void LogCouldNotGetTileSourceInfo(ILogger logger, System.Net.HttpStatusCode StatusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Max zoom level not in tile source info, using default max zoom: {MaxZoom}")]
    private static partial void LogMissingMaxZoom(ILogger logger, int MaxZoom);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Tile source info does not contain any tile urls")]
    private static partial void LogNoTileUrl(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Using url '{Url}', max zoom: {MaxZoom}")]
    private static partial void LogUsingTileUrl(ILogger logger, string Url, int MaxZoom);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to tile database")]
    private static partial void LogConnectingToTileDatabase(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Could not connect to tile database")]
    private static partial void LogCouldNotConnectToTileDatabase(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The provided connection string is: '{TileDatabaseConnectionString}', make sure that it is in the correct format")]
    private static partial void LogTileDatabaseConnectionStringFormatInvalid(ILogger logger, string TileDatabaseConnectionString);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to tile database")]
    private static partial void LogConnectedToTileDatabase(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "No tile data source provided")]
    private static partial void LogNoTileDataSourceProvided(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loading static data")]
    private static partial void LogLoadingStaticData(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Failed to load static data")]
    private static partial void LogLoadStaticDataError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded static data")]
    private static partial void LogLoadedStaticData(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to event bus")]
    private static partial void LogConnectingToEventBus(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Could not connect to event bus")]
    private static partial void LogConnectToEventBusError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to event bus")]
    private static partial void LogConnectedToEventBus(ILogger logger);
}