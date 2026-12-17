using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using MCEPatcher.Core;

namespace Solace.WebPortal.Features.Patcher;

[Handler]
[MapGet("/api/patcher/arcore.aar")]
public static partial class GetArCoreArchive
{
    private static readonly SemaphoreSlim FetchLock = new(1, 1);
    private static byte[]? _cachedBytes;

    public sealed record Query;

    private static async ValueTask<IResult> HandleAsync(
        Query _,
        IHttpClientFactory httpClientFactory,
        CancellationToken cancellationToken
    )
    {
        var bytes = _cachedBytes;
        if (bytes is null)
        {
            await FetchLock.WaitAsync(cancellationToken);
            try
            {
                bytes = _cachedBytes;
                if (bytes is null)
                {
                    using var client = httpClientFactory.CreateClient();
                    bytes = await client.GetByteArrayAsync(ArCoreUpdater.DownloadUrl, cancellationToken);
                    _cachedBytes = bytes;
                }
            }
            finally
            {
                FetchLock.Release();
            }
        }

        return Results.File(bytes, "application/octet-stream", "core-arcore.aar");
    }
}
