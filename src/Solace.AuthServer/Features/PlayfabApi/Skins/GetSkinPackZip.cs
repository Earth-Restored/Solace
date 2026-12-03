using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.PlayfabApi.Skins;

[Handler]
[MapGet("playfab/skins/{PackIdParam}")]
public sealed partial class GetSkinPackZip(
    SkinPackService skinPackService,
    IDbContextFactory<EarthDbContext> earthDbFactory
)
{
    public sealed record Query
    {
        [FromRoute]
        public required string PackIdParam { get; init; }
    }

    private async ValueTask<Results<FileContentHttpResult, NotFound>> HandleAsync(
        Query query,
        CancellationToken cancellationToken
    )
    {
        var rawId = query.PackIdParam;
        if (rawId.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            rawId = rawId[..^4];
        }

        if (!Guid.TryParse(rawId, out var packId))
        {
            return TypedResults.NotFound();
        }

        var zipBytes = await skinPackService.TryGetSkinPackZipAsync(packId, earthDbFactory, cancellationToken);
        if (zipBytes is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.File(zipBytes, "application/zip", $"{packId}.zip", enableRangeProcessing: true);
    }
}
