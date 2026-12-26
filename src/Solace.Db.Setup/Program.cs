using System.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Solace.Common;
using Solace.Db.Earth;
using Solace.Db.Playfab;
using Solace.ServiceDefaults;
using Solace.WebPortal.Data;

namespace Solace.Db.Setup;

#pragma warning disable MA0048 // File name must match type name
public static partial class DbSetupHost
#pragma warning restore MA0048 // File name must match type name
{
    public static async Task RunAsync(SolaceServiceHostOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var builder = Host.CreateApplicationBuilder(options.CreateHostApplicationBuilderSettings(typeof(DbSetupHost).Assembly.GetName().Name!));
        options.ApplyTo(builder);

        ConfigureServices(builder);

        using var app = builder.Build();
        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        if (options.LoggerFactory is null)
        {
            GlobalLoggerFactory.Initialize(loggerFactory);
        }

        await app.Services.GetRequiredService<DbMigrationService>().MigrateAllAsync(cancellationToken);
    }

    internal static void ConfigureServices(HostApplicationBuilder builder)
    {
        builder.AddServiceDefaults();

        var earthDbConnectionString = builder.Configuration.GetConnectionString("EarthDb")
            ?? throw new InvalidOperationException("Connection string 'EarthDb' is not configured.");
        var playfabDbConnectionString = builder.Configuration.GetConnectionString("PlayfabDb")
            ?? throw new InvalidOperationException("Connection string 'PlayfabDb' is not configured.");
        var webPortalDbConnectionString = builder.Configuration.GetConnectionString("WebPortalDb")
            ?? throw new InvalidOperationException("Connection string 'WebPortalDb' is not configured.");

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.Configure<IdentityOptions>(options =>
        {
            options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        });
        builder.Services.AddDbContext<EarthDbContext>(options =>
            EarthDbContext.ConfigureBuilder(options, earthDbConnectionString));
        builder.Services.AddDbContext<PlayfabDbContext>(options =>
            PlayfabDbContext.ConfigureBuilder(options, playfabDbConnectionString));
        builder.Services.AddDbContext<ApplicationDbContext>(options =>
            ApplicationDbContext.ConfigureBuilder(options, webPortalDbConnectionString));

        builder.Services.AddSingleton<DbMigrationService>();
    }
}

internal sealed partial class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (!Debugger.IsAttached)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                Console.Error.WriteLine($"Unhandled exception: {e.ExceptionObject}");

                try
                {
                    var logger = GlobalLoggerFactory.CreateLogger(nameof(Program));
                    LogUnhandledException(logger, e.ExceptionObject as Exception);
                }
                catch
                {
                    Console.Error.WriteLine("Unhandled exception before logger initialization");
                }

                Console.Out.Flush();
                Console.Error.Flush();

                Environment.Exit(2);
            };
        }

        var builder = Host.CreateApplicationBuilder(args);
        DbSetupHost.ConfigureServices(builder);

        using var app = builder.Build();

        using var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        GlobalLoggerFactory.Initialize(loggerFactory);

        var programLogger = loggerFactory.CreateLogger(nameof(Program));

        try
        {
            await app.Services.GetRequiredService<DbMigrationService>().MigrateAllAsync();
        }
        catch (Exception exception)
        {
            LogFatalErrorDuringDbSetup(programLogger, exception);
            return 1;
        }

        return 0;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Unhandled exception")]
    private static partial void LogUnhandledException(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Fatal error during database setup")]
    private static partial void LogFatalErrorDuringDbSetup(ILogger logger, Exception exception);
}
