using BitcoderCZ.IO;
using Solace.Common;
using Solace.ObjectStore.Server.Services;
using Solace.ServiceDefaults;
using System.Diagnostics;
#if USE_SHARED_LIBS
using System.Runtime.Loader;
#endif
namespace Solace.ObjectStore.Server;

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
public static partial class ObjectStoreServerHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task<HostedServiceHandle> StartAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (app, exitCode) = BuildAndValidateApp(args: null, options);
        if (app is null)
        {
            throw new InvalidOperationException($"ObjectStore failed to initialize (exit code {exitCode}).");
        }

        await app.StartAsync(cancellationToken);
        return new HostedServiceHandle("ObjectStore", app);
    }

    internal static (WebApplication? App, int ExitCode) BuildAndValidateApp(string[]? args, SolaceServiceHostOptions? hostOptions)
    {
        var builder = hostOptions is null
            ? WebApplication.CreateSlimBuilder(args ?? [])
            : WebApplication.CreateSlimBuilder(hostOptions.CreateWebApplicationOptions(typeof(ObjectStoreServerHost).Assembly.GetName().Name!, args));

        hostOptions?.ApplyTo(builder);

        builder.AddServiceDefaults();
        builder.WebHost.UseKestrelHttpsConfiguration();

        builder.Services.AddGrpc();

        var dataDirectory = Path.GetFullPath(builder.Configuration.GetValue<string>("DataDirectory", "data/object_store"));

        builder.Services.AddSingleton(new DataStore(new AbsoluteDirectory(dataDirectory)));

        var app = builder.Build();

        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (hostOptions?.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        var logger = loggerFactory.CreateLogger(nameof(ObjectStoreServerHost));
        LogDataStoragePath(logger, dataDirectory);
        try
        {
            var testPath = Path.Combine(dataDirectory, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(testPath, "test");
            File.Delete(testPath);
        }
        catch (Exception exception)
        {
            LogDataDirectoryNotWritable(logger, exception, dataDirectory);
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return (null, 2);
        }

        app.MapGrpcService<ObjectStoreServiceImpl>();

        app.MapDefaultEndpoints();

        app.MapGet("/", () => "Communication with gRPC endpoints must be made through a gRPC client.");

        return (app, 0);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Using {Path} for data storage")]
    private static partial void LogDataStoragePath(ILogger logger, string Path);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Object store data directory '{Path}' is not writable by the process. Check bind-mount ownership and permissions")]
    private static partial void LogDataDirectoryNotWritable(ILogger logger, Exception exception, string Path);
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

        var (app, exitCode) = ObjectStoreServerHost.BuildAndValidateApp(args, hostOptions: null);
        if (app is null)
        {
            return exitCode;
        }

        await using (app)
        {
            await app.RunAsync();
        }

        return 0;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);
}
