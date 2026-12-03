using System.Diagnostics;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using OData2Linq;
using Solace.AuthServer.Features.PlayfabApi.Skins;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.PlayfabApi.Catalog;

[Handler]
[MapPost("Catalog/Search")]
[MapGroup<PlayfabApiGroup>]
public sealed partial class Search(
    CatalogService catalog,
    SkinPackService skinPackService,
    IDbContextFactory<EarthDbContext> earthDbFactory,
    IHttpContextAccessor httpContextAccessor,
    ILogger<Search> logger
)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public sealed record Response(
        IEnumerable<CatalogItem> Items,
        string ConfigurationName,
        int? Count
    );

    private async ValueTask<Ok<OkResponse<Response>>> HandleAsync(
        SearchRequest query,
        CancellationToken cancellationToken
    )
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        IEnumerable<CatalogItem> items;
        int? count = null;
        try
        {
            // The client asks for one platform tag equal to both the store and the title, which never matches,
            // so split it into one check per tag. Each platform sends its own store, e.g. android.googleplay or ios.store.
            var filter = GetPlatformFilterRegex().Replace(query.Filter, "platforms/any(${var}: ${var} eq '${first}') and platforms/any(${var}: ${var} eq '${second}')");

            var customSkinItems = await skinPackService.GetMatchingCatalogItemsAsync(filter, earthDbFactory, cancellationToken);
            var itemsQueryOData = await catalog.CreateItemsQueryAsync(
                customSkinItems.Count > 0 ? customSkinItems : null,
                cancellationToken
            );

            itemsQueryOData = itemsQueryOData.Filter(filter);

            if (query.OrderBy is { } orderBy)
            {
                itemsQueryOData = itemsQueryOData.OrderBy(orderBy);
            }

            var itemsQuery = itemsQueryOData.ToOriginalQuery();

            if (query.Count)
            {
                count = itemsQuery.Count();
            }

            if (query.Skip is { } skip)
            {
                itemsQuery = itemsQuery.Skip(skip);
            }

            if (query.Top is { } top)
            {
                itemsQuery = itemsQuery.Take(top);
            }

            items = itemsQuery
                .ToArray()
                .Select(item => catalog.FixItemUrls(item, httpContext.Request));
        }
        catch (Exception exception)
        {
            LogSearchError(exception);
            items = [];
        }

        var response = new Response(
            items,
            "DEFAULT",
            count
        );

        httpContext.Response.Headers.Append("access-control-allow-credentials", "true");
        httpContext.Response.Headers.Append("access-control-allow-headers", "Content-Type, Content-Encoding, X-Authentication, X-Authorization, X-PlayFabSDK, X-ReportErrorAsSuccess, X-SecretKey, X-EntityToken, Authorization, x-ms-app, x-ms-client-request-id, x-ms-user-id, traceparent, tracestate, Request-Id");
        httpContext.Response.Headers.Append("access-control-allow-methods", "GET, POST");
        httpContext.Response.Headers.Append("access-control-allow-origin", "*");

        return TypedResults.Ok(new OkResponse<Response>(
            200,
            "OK",
            response
        ));
    }

    [GeneratedRegex(@"platforms/any\((?<var>\w+): \k<var> eq '(?<first>[^']*)' and \k<var> eq '(?<second>[^']*)'\)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 200)]
    private static partial Regex GetPlatformFilterRegex();

    [LoggerMessage(Level = LogLevel.Error, Message = "An error occured while searching for items")]
    private partial void LogSearchError(Exception exception);
}