using System.Diagnostics;
using Solace.EventBus.Client;
using Solace.StaticData;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Solace.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Solace.ServiceDefaults;
#if USE_SHARED_LIBS
using System.Runtime.Loader;
#endif

namespace Solace.TappablesGenerator;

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
public static partial class TappablesGeneratorHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<HostedServiceHandle> StartAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (app, eventBusClient, exitCode) = await App.BuildAndInitializeAsync(args: null, options);
        if (app is null || eventBusClient is null)
        {
            throw new InvalidOperationException($"TappablesGenerator failed to initialize (exit code {exitCode}).");
        }

        await app.StartAsync(cancellationToken);
        return new HostedServiceHandle("TappablesGenerator", app, onDisposed: () => eventBusClient.DisposeAsync());
    }
}

#pragma warning disable MA0048 // File name must match type name
internal static partial class App
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<int> RunAsync(string[] args)
    {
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
        SolaceServiceHostOptions? hostOptions)
    {
        var builder = hostOptions is null
            ? WebApplication.CreateSlimBuilder(args ?? [])
            : WebApplication.CreateSlimBuilder(hostOptions.CreateWebApplicationOptions(typeof(TappablesGeneratorHost).Assembly.GetName().Name!, args));

        hostOptions?.ApplyTo(builder);

        builder.AddServiceDefaults();
        builder.WebHost.UseKestrelHttpsConfiguration();

        builder.Services.AddSingleton<StartupDependencies>();
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().EventBus);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().StaticData);
        builder.Services.AddSingleton<TappableGenerator>();
        builder.Services.AddSingleton<EncounterGenerator>();
        builder.Services.AddSingleton<Spawner>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Spawner>());
        builder.Services.AddSingleton<ActiveTiles>();

        var app = builder.Build();

        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (hostOptions?.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        var programLogger = loggerFactory.CreateLogger(nameof(Program));

        app.MapDefaultEndpoints();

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
            return (null, null, 3);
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
            return (null, null, 4);
        }

        LogConnectedToEventBus(programLogger);

        // init stuff that requires logger but needs to be injected
        var startupDeps = app.Services.GetRequiredService<StartupDependencies>();
        startupDeps.StaticData = staticData;
        startupDeps.EventBus = eventBusClient;

        // init stuff that needs async initialization
        var spawner = app.Services.GetRequiredService<Spawner>();
        var activeTiles = app.Services.GetRequiredService<ActiveTiles>();
        spawner.GetActiveTiles = activeTiles.GetActiveTiles;
        await activeTiles.InitializeAsync(eventBusClient);

        return (app, eventBusClient, 0);
    }

    internal sealed class StartupDependencies
    {
        public EventBusClient EventBus { get; set; } = null!;
        public StaticData.StaticDataProvider StaticData { get; set; } = null!;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);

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
