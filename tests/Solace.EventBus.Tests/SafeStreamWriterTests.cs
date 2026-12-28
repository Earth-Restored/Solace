using Grpc.Core;

namespace Solace.EventBus.Tests;

public sealed class SafeStreamWriterTests
{
    private sealed class ConcurrencyTrackingWriter<T> : IAsyncStreamWriter<T>
    {
        private int _activeWriters;
        public int MaxObservedConcurrency { get; private set; }
        public List<T> Written { get; } = [];
        public WriteOptions? WriteOptions { get; set; }

        public async Task WriteAsync(T message)
        {
            var current = Interlocked.Increment(ref _activeWriters);
            if (current > MaxObservedConcurrency)
            {
                MaxObservedConcurrency = current;
            }

            try
            {
                await Task.Delay(5);
                Written.Add(message);
            }
            finally
            {
                Interlocked.Decrement(ref _activeWriters);
            }
        }
    }

    [Test]
    public async Task WriteAsync_SerializesConcurrentWrites()
    {
        var inner = new ConcurrencyTrackingWriter<int>();
        using var writer = new SafeStreamWriter<int>(inner);

        var tasks = Enumerable.Range(0, 15).Select(i => writer.WriteAsync(i)).ToArray();
        await Task.WhenAll(tasks);

        await Assert.That(inner.MaxObservedConcurrency).IsEqualTo(1);
        await Assert.That(inner.Written.Count).IsEqualTo(15);
    }

    [Test]
    public async Task WriteAsync_CanceledToken_ThrowsOperationCanceledException()
    {
        var inner = new ConcurrencyTrackingWriter<int>();
        using var writer = new SafeStreamWriter<int>(inner);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var action = () => writer.WriteAsync(1, cts.Token);
        await Assert.That(action).Throws<OperationCanceledException>();
    }
}
