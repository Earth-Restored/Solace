using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Solace.ApiServer.Types.Catalog;
using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Features.Catalog;

[Handler]
[MapGet("journal/catalog")]
[MapGroup<ApiV1Group>]
internal static partial class GetJournalCatalog
{
    internal readonly record struct Query;

    private static ValueTask<EarthApiResponse<JournalCatalog>> HandleAsync(
        Query query,
        CatalogResponseCacheService responseCache,
        CancellationToken cancellationToken)
    {
        _ = (query, cancellationToken);
        return ValueTask.FromResult(new EarthApiResponse<JournalCatalog>(responseCache.GetJournalCatalog()));
    }
}
