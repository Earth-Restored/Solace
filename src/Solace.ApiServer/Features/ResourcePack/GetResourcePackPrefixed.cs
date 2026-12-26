using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Features.ResourcePack;

[Handler]
[MapGet("1/api/v1.1/resourcepacks/2020.1217.02/default")]
internal static partial class GetResourcePackPrefixed
{
    internal readonly record struct Query;

    private static ValueTask<Results<Ok<EarthApiResponse<ResourcePackResponse[]>>, NotFound>> HandleAsync(
        Query query,
        ResourcePackService resourcePackService,
        ILogger<GetResourcePack> logger,
        CancellationToken cancellationToken)
    {
        _ = (query, cancellationToken);
        return GetResourcePack.Execute(resourcePackService, logger);
    }
}
