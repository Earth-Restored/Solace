using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Solace.ServiceDefaults.Tests;

public sealed class ServiceDefaultsTests
{
    private sealed class FakeAsyncHost(Action<string> record) : IHost, IAsyncDisposable
    {
        public IServiceProvider Services { get; } = new ServiceCollection().BuildServiceProvider();
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            record("host.StopAsync");
            return Task.CompletedTask;
        }
        public void Dispose() => record("host.Dispose");
        public ValueTask DisposeAsync()
        {
            record("host.DisposeAsync");
            return ValueTask.CompletedTask;
        }
    }

    [Test]
    public async Task HttpContextTimeProvider_AppliesValidHeaderAndIgnoresInvalidOrMissing()
    {
        var accessor = new HttpContextAccessor();
        var provider = new HttpContextTimeProvider(accessor);

        var baseline = TimeProvider.System.GetUtcNow();
        await Assert.That(Math.Abs((provider.GetUtcNow() - baseline).TotalSeconds)).IsLessThan(5);

        var ctx = new DefaultHttpContext();
        ctx.Request.Headers[HttpContextTimeProvider.TimeOffsetHeaderName] = "02:00:00";
        accessor.HttpContext = ctx;

        var shifted = provider.GetUtcNow();
        await Assert.That((shifted - TimeProvider.System.GetUtcNow()).TotalMinutes).IsGreaterThan(119);

        ctx.Request.Headers[HttpContextTimeProvider.TimeOffsetHeaderName] = "-01:00:00";
        var negativeShifted = provider.GetUtcNow();
        await Assert.That((negativeShifted - TimeProvider.System.GetUtcNow()).TotalMinutes).IsLessThan(-59);

        ctx.Request.Headers[HttpContextTimeProvider.TimeOffsetHeaderName] = "not-a-timespan";
        await Assert.That(Math.Abs((provider.GetUtcNow() - TimeProvider.System.GetUtcNow()).TotalSeconds)).IsLessThan(5);
    }

    [Test]
    public async Task HostedServiceHandle_StopAsync_IsIdempotentAndPreservesOrder()
    {
        var events = new List<string>();
        var host = new FakeAsyncHost(events.Add);
        var handle = new HostedServiceHandle(
            "test-svc",
            host,
            onStopping: () => { events.Add("onStopping"); return ValueTask.CompletedTask; },
            onDisposed: () => { events.Add("onDisposed"); return ValueTask.CompletedTask; });

        await handle.StopAsync();
        await handle.StopAsync();
        await handle.DisposeAsync();

        await Assert.That(handle.ServiceName).IsEqualTo("test-svc");
        await Assert.That(events).IsEquivalentTo(["onStopping", "host.StopAsync", "host.DisposeAsync", "onDisposed"]);
    }

    [Test]
    public async Task HostedServiceHandle_OnStoppingThrows_StillStopsAndDisposesHost()
    {
        var events = new List<string>();
        var host = new FakeAsyncHost(events.Add);
        var handle = new HostedServiceHandle(
            "throwing-svc",
            host,
            onStopping: () => throw new InvalidOperationException("stop hook failed"),
            onDisposed: () => { events.Add("onDisposed"); return ValueTask.CompletedTask; });

        await Assert.That(() => handle.StopAsync()).Throws<InvalidOperationException>();
        await Assert.That(events).IsEquivalentTo(["host.StopAsync", "host.DisposeAsync", "onDisposed"]);
    }

    [Test]
    public async Task SolaceServiceHostOptions_CreatesOptionsAndAppliesConfiguration()
    {
        var opts = new SolaceServiceHostOptions
        {
            EnvironmentName = "Testing",
            ContentRootPath = "/tmp",
            WebRootPath = "/tmp/www",
            ListenAddress = IPAddress.Loopback,
            ListenPort = 12345,
            DisableOpenTelemetry = true,
            LoggerFactory = NullLoggerFactory.Instance,
            Configuration = new Dictionary<string, string?>(StringComparer.Ordinal) { ["Custom:Key"] = "Val" },
        };

        var webOpts = opts.CreateWebApplicationOptions("TestApp");
        await Assert.That(webOpts.ApplicationName).IsEqualTo("TestApp");
        await Assert.That(webOpts.EnvironmentName).IsEqualTo("Testing");

        var hostSettings = opts.CreateHostApplicationBuilderSettings("TestWorker");
        await Assert.That(hostSettings.ApplicationName).IsEqualTo("TestWorker");
        await Assert.That(hostSettings.EnvironmentName).IsEqualTo("Testing");

        var builder = Host.CreateApplicationBuilder();
        opts.ApplyTo(builder);

        await Assert.That(builder.Configuration["Custom:Key"]).IsEqualTo("Val");
        await Assert.That(builder.Configuration["Solace:DisableOpenTelemetry"]).IsEqualTo("true");
    }
}
