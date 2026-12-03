using System.Diagnostics;
using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.AuthServer.Features.PlayfabApi.Skins;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.PlayfabApi.Catalog;

[Handler]
[MapPost("Catalog/GetPublishedItem")]
[MapGroup<PlayfabApiGroup>]
public sealed partial class GetPublishedItem(
    CatalogService catalog,
    SkinPackService skinPackService,
    IDbContextFactory<EarthDbContext> earthDbFactory,
    IHttpContextAccessor httpContextAccessor
)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Query(
        string? ItemId
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Response(
        CatalogItem Item
    );

    private async ValueTask<Results<Ok<OkResponse<Response>>, Ok<ErrorResponse>, NotFound>> HandleAsync(
        Query query,
        CancellationToken cancellationToken
    )
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        if (!Guid.TryParse(query.ItemId, out var itemId))
        {
            return TypedResults.Ok(new ErrorResponse(
                400,
                "BadRequest",
                "InvalidParams",
                1000,
                "Invalid input parameters",
                new(StringComparer.Ordinal)
                {
                    ["ItemId"] = ["The ItemId field is required."],
                }
            ));
        }

        var item = await catalog.TryGetItemAsync(itemId, cancellationToken)
            ?? await skinPackService.TryGetCatalogItemAsync(itemId, earthDbFactory, cancellationToken);

        if (item is null)
        {
            // TODO: fake not found
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(new OkResponse<Response>(
            200,
            "OK",
            new Response(
                catalog.FixItemUrls(item, httpContext.Request)
            )
        ));
    }
}