using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Features.ResourcePack;

[Handler]
[MapGet("api/v1.1/resourcepacks/2020.1217.02/default")]
internal sealed partial class GetResourcePack(
    ResourcePackService resourcePackService,
    ILogger<GetResourcePack> logger)
{
    internal readonly record struct Query;

    private ValueTask<Results<Ok<EarthApiResponse<ResourcePackResponse[]>>, NotFound>> HandleAsync(
        Query query,
        CancellationToken cancellationToken)
    {
        _ = (query, cancellationToken);
        return Execute(resourcePackService, logger);
    }

    internal static ValueTask<Results<Ok<EarthApiResponse<ResourcePackResponse[]>>, NotFound>> Execute(
        ResourcePackService resourcePackService,
        ILogger logger)
    {
        var pack = resourcePackService.GetActiveResourcePack();
        if (pack is null)
        {
            LogResourcepackNotFound(logger);
            return ValueTask.FromResult<Results<Ok<EarthApiResponse<ResourcePackResponse[]>>, NotFound>>(TypedResults.NotFound());
        }

        return ValueTask.FromResult<Results<Ok<EarthApiResponse<ResourcePackResponse[]>>, NotFound>>(TypedResults.Ok(new EarthApiResponse<ResourcePackResponse[]>([
            new(
                0,
                [2020, 1214, pack.BuildNumber],
                pack.RelativePath,
                pack.VersionString,
                ResourcePackService.GenoaPackId
            ),
        ])));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Resource pack file not found")]
    private static partial void LogResourcepackNotFound(ILogger logger);
}
