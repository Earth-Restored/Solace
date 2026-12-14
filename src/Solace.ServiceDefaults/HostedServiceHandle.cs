using Microsoft.Extensions.Hosting;

namespace Solace.ServiceDefaults;

public sealed class HostedServiceHandle : IAsyncDisposable
{
    private readonly IHost _host;
    private readonly Func<ValueTask>? _onStopping;
    private readonly Func<ValueTask>? _onDisposed;
    private int _disposed;

    public HostedServiceHandle(
        string serviceName,
        IHost host,
        Func<ValueTask>? onStopping = null,
        Func<ValueTask>? onDisposed = null)
    {
        ArgumentNullException.ThrowIfNull(serviceName);
        ArgumentNullException.ThrowIfNull(host);

        ServiceName = serviceName;
        _host = host;
        _onStopping = onStopping;
        _onDisposed = onDisposed;
    }

    public string ServiceName { get; }

    public IServiceProvider Services => _host.Services;

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (_onStopping is not null)
            {
                await _onStopping();
            }
        }
        finally
        {
            try
            {
                await _host.StopAsync(cancellationToken);
            }
            finally
            {
                if (_host is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync();
                }
                else
                {
                    _host.Dispose();
                }

                if (_onDisposed is not null)
                {
                    await _onDisposed();
                }
            }
        }
    }

    public ValueTask DisposeAsync()
        => new(StopAsync(CancellationToken.None));
}
