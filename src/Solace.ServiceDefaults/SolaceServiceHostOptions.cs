using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Solace.ServiceDefaults;

public sealed class SolaceServiceHostOptions
{
    public IReadOnlyDictionary<string, string?> Configuration { get; init; } = new Dictionary<string, string?>(StringComparer.Ordinal);

    public string? EnvironmentName { get; init; }

    public string? ContentRootPath { get; init; }

    public string? WebRootPath { get; init; }

    public ILoggerFactory? LoggerFactory { get; init; }

    public IPAddress? ListenAddress { get; init; }

    public int? ListenPort { get; init; }

    public HttpProtocols ListenProtocols { get; init; } = HttpProtocols.Http1;

    public string? DataProtectionKeysDirectory { get; init; }

    public bool DisableOpenTelemetry { get; init; }

    public WebApplicationOptions CreateWebApplicationOptions(string applicationName, string[]? args = null)
        => new()
        {
            Args = args,
            ApplicationName = applicationName,
            EnvironmentName = EnvironmentName,
            ContentRootPath = ContentRootPath,
            WebRootPath = WebRootPath,
        };

    public HostApplicationBuilderSettings CreateHostApplicationBuilderSettings(string applicationName, string[]? args = null)
        => new()
        {
            Args = args,
            ApplicationName = applicationName,
            EnvironmentName = EnvironmentName,
            ContentRootPath = ContentRootPath,
        };

    public void ApplyTo(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (Configuration.Count > 0)
        {
            builder.Configuration.AddInMemoryCollection(Configuration);
        }

        if (DisableOpenTelemetry)
        {
            builder.Configuration.AddInMemoryCollection([new KeyValuePair<string, string?>("Solace:DisableOpenTelemetry", "true")]);
        }

        builder.Services.Replace(ServiceDescriptor.Singleton<IHostLifetime, NoOpHostLifetime>());

        if (LoggerFactory is not null)
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new ForwardingLoggerProvider(LoggerFactory));
        }

        var address = ListenAddress ?? IPAddress.Loopback;
        var port = ListenPort ?? 0;
        var protocols = ListenProtocols;
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(address, port, listenOptions =>
            {
                listenOptions.Protocols = protocols;
            });
        });
    }

    public void ApplyTo(HostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (Configuration.Count > 0)
        {
            builder.Configuration.AddInMemoryCollection(Configuration);
        }

        if (DisableOpenTelemetry)
        {
            builder.Configuration.AddInMemoryCollection([new KeyValuePair<string, string?>("Solace:DisableOpenTelemetry", "true")]);
        }

        builder.Services.Replace(ServiceDescriptor.Singleton<IHostLifetime, NoOpHostLifetime>());

        if (LoggerFactory is not null)
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new ForwardingLoggerProvider(LoggerFactory));
        }
    }

    private sealed class NoOpHostLifetime : IHostLifetime
    {
        public async Task WaitForStartAsync(CancellationToken cancellationToken)
        {
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
        }
    }

    private sealed class ForwardingLoggerProvider(ILoggerFactory target) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)
            => target.CreateLogger(categoryName);

        public void Dispose()
        {
            // intentionally does not dispose the shared outer ILoggerFactory
        }
    }
}
