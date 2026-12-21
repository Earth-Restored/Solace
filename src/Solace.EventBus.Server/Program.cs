using Solace.Common;
using Solace.EventBus.Server.Services;
using Solace.ServiceDefaults;
using System.Diagnostics;
#if USE_SHARED_LIBS
using System.Runtime.Loader;
#endif

namespace Solace.EventBus.Server;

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
public static partial class EventBusServerHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<HostedServiceHandle> StartAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var app = BuildApp(args: null, options);
        await app.StartAsync(cancellationToken);
        return new HostedServiceHandle("EventBus", app);
    }

    internal static WebApplication BuildApp(string[]? args, SolaceServiceHostOptions? hostOptions)
    {
        var builder = hostOptions is null
            ? WebApplication.CreateSlimBuilder(args ?? [])
            : WebApplication.CreateSlimBuilder(hostOptions.CreateWebApplicationOptions(typeof(EventBusServerHost).Assembly.GetName().Name!, args));

        hostOptions?.ApplyTo(builder);

        builder.AddServiceDefaults();
        builder.WebHost.UseKestrelHttpsConfiguration();

        builder.Services.AddGrpc();

        builder.Services.AddSingleton<EventBusServiceImpl.State>();

        var app = builder.Build();

        if (hostOptions?.LoggerFactory is null)
        {
            var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        app.MapGrpcService<EventBusServiceImpl>();

        app.MapDefaultEndpoints();

        app.MapGet("/", () => "Communication with gRPC endpoints must be made through a gRPC client.");

        return app;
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

        await using var app = EventBusServerHost.BuildApp(args, hostOptions: null);

        await app.RunAsync();

        return 0;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);
}
