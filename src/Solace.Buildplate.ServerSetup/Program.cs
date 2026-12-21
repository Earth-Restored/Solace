using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Solace.Common;
using Solace.ServiceDefaults;

namespace Solace.Buildplate.ServerSetup;

#pragma warning disable MA0048 // File name must match type name
public static partial class BuildplateServerSetupHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task RunAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
        {
            throw new PlatformNotSupportedException("Unsupported OS, supported: windows, linux, android");
        }

        var builder = Host.CreateApplicationBuilder(options.CreateHostApplicationBuilderSettings(typeof(BuildplateServerSetupHost).Assembly.GetName().Name!));
        options.ApplyTo(builder);

        if (!builder.Configuration.GetValue<bool>("AcceptMinecraftEula", false))
        {
            throw new InvalidOperationException("You must accept the Minecraft EULA (set AcceptMinecraftEula to true).");
        }

        builder.AddServiceDefaults();
        builder.Services.AddSingleton<SetupService>();

        using var app = builder.Build();
        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (options.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
        {
            await app.Services.GetRequiredService<SetupService>().SetupAsync(cancellationToken);
        }
    }
}

internal sealed partial class Program
{
    private static async Task<int> Main(string[] args)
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

        // ProcessStartInfo.KillOnParentExit currently only supported on these
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
        {
            Console.WriteLine("Unsupported OS, supported: windows, linux, android");
            return 1;
        }

        var builder = Host.CreateApplicationBuilder(args);

        if (!builder.Configuration.GetValue<bool>("AcceptMinecraftEula", false))
        {
            Console.Write("Error: you must accept the minecraft eula, change AcceptMinecraftEula to true");
            return 1;
        }

        builder.AddServiceDefaults();

        builder.Services.AddSingleton<SetupService>();

        using var app = builder.Build();

        using var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        GlobalLoggerFactory.Initialize(loggerFactory);

        var programLogger = loggerFactory.CreateLogger(nameof(Program));

        try
        {
            await app.Services.GetRequiredService<SetupService>().SetupAsync();
        }
        catch (IOException exception)
        {
            LogFatalErrorDuringServerSetup(programLogger, exception);
            loggerFactory.Dispose();
            return 1;
        }

        return 0;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Fatal error during server setup")]
    private static partial void LogFatalErrorDuringServerSetup(ILogger logger, Exception exception);
}
