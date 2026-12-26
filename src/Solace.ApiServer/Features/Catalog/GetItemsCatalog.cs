using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Solace.ApiServer.Types.Catalog;
using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Features.Catalog;

[Handler]
[MapGet("inventory/catalogv3")]
[MapGroup<ApiV1Group>]
internal static partial class GetItemsCatalog
{
    internal readonly record struct Query;

    private static ValueTask<EarthApiResponse<ItemsCatalog>> HandleAsync(
        Query query,
        CatalogResponseCacheService responseCache,
        CancellationToken cancellationToken)
    {
        _ = (query, cancellationToken);
        return ValueTask.FromResult(new EarthApiResponse<ItemsCatalog>(responseCache.GetItemsCatalog()));
    }
}
