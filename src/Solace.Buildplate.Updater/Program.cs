using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Solace.Common;
using Solace.EventBus.Client;
using Solace.ServiceDefaults;

namespace Solace.Buildplate.Updater;

#pragma warning disable MA0048 // File name must match type name
public static partial class BuildplateUpdaterHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<HostedServiceHandle> StartAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        // ProcessStartInfo.KillOnParentExit currently only supported on these
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
        {
            throw new PlatformNotSupportedException("Unsupported OS, supported: windows, linux, android");
        }

        var builder = WebApplication.CreateSlimBuilder(options.CreateWebApplicationOptions(typeof(BuildplateUpdaterHost).Assembly.GetName().Name!));
        options.ApplyTo(builder);

        if (!builder.Configuration.GetValue<bool>("AcceptMinecraftEula", false))
        {
            throw new InvalidOperationException("You must accept the Minecraft EULA (set AcceptMinecraftEula to true).");
        }

        builder.AddServiceDefaults();
        builder.WebHost.UseKestrelHttpsConfiguration();

        builder.Services.AddSingleton<Program.StartupDependencies>();
        builder.Services.AddSingleton(sp => sp.GetRequiredService<Program.StartupDependencies>().EventBus);
        builder.Services.AddSingleton<BuildplateUpdater>();
        builder.Services.AddHostedService<EventBusBuildplateUpdater>();

        var app = builder.Build();
        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (options.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        var logger = loggerFactory.CreateLogger(nameof(BuildplateUpdaterHost));
        app.MapDefaultEndpoints();

        var eventBusConnectionString = builder.Configuration["services:event-bus:http:0"]
            ?? throw new InvalidOperationException("Missing configuration key 'services:event-bus:http:0'.");

        var eventBusClient = await EventBusClient.ConnectAsync(eventBusConnectionString, logger);
        app.Services.GetRequiredService<Program.StartupDependencies>().EventBus = eventBusClient;

        await app.StartAsync(cancellationToken);
        return new HostedServiceHandle("BuildplateUpdater", app, onDisposed: () => eventBusClient.DisposeAsync());
    }
}

internal sealed partial class Program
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

        // ProcessStartInfo.KillOnParentExit currently only supported on these
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
        {
            Console.WriteLine("Unsupported OS, supported: windows, linux, android");
            return 1;
        }

        var builder = WebApplication.CreateSlimBuilder(args);

        if (!builder.Configuration.GetValue<bool>("AcceptMinecraftEula", false))
        {
            Console.Write("Error: you must accept the minecraft eula, change AcceptMinecraftEula to true");
            return 1;
        }

        builder.AddServiceDefaults();
        builder.WebHost.UseKestrelHttpsConfiguration();

        builder.Services.AddSingleton<StartupDependencies>();
        builder.Services.AddSingleton(sp => sp.GetRequiredService<StartupDependencies>().EventBus);
        builder.Services.AddSingleton<BuildplateUpdater>();
        builder.Services.AddHostedService<EventBusBuildplateUpdater>();

        using var app = builder.Build();

        using var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        GlobalLoggerFactory.Initialize(loggerFactory);

        var programLogger = loggerFactory.CreateLogger(nameof(Program));

        app.MapDefaultEndpoints();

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
            loggerFactory.Dispose();
            return 1;
        }

        LogConnectedToEventBus(programLogger);

        // init stuff that requires logger but needs to be injected
        var startupDeps = app.Services.GetRequiredService<StartupDependencies>();
        startupDeps.EventBus = eventBusClient;

        await app.RunAsync();
        return 0;
    }

    internal sealed class StartupDependencies
    {
        public EventBusClient EventBus { get; set; } = null!;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to event bus")]
    private static partial void LogConnectingToEventBus(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Could not connect to event bus")]
    private static partial void LogConnectToEventBusError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to event bus")]
    private static partial void LogConnectedToEventBus(ILogger logger);
}