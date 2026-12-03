using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Solace.AuthServer.Features.XboxLive.Sisu;

// XAL opens the authorize WebPage (Xbox's welcome/gamertag page); with no status in the redirect it assumes success
[Handler]
[MapGet("client")]
[MapGroup<SisuGroup>]
public static partial class SisuClient
{
    public sealed record Query
    {
        [FromQuery(Name = "redirect")]
        public string? Redirect { get; init; }

        [FromQuery(Name = "state")]
        public string? State { get; init; }
    }

    private static ValueTask<Results<RedirectHttpResult, BadRequest>> HandleAsync(
        Query query,
        CancellationToken cancellationToken)
    {
        if (query.Redirect is null || !query.Redirect.StartsWith("ms-xal-", StringComparison.OrdinalIgnoreCase))
        {
            return ValueTask.FromResult<Results<RedirectHttpResult, BadRequest>>(TypedResults.BadRequest());
        }

        var target = query.State is null
            ? query.Redirect
            : $"{query.Redirect}?state={Uri.EscapeDataString(query.State)}";

        return ValueTask.FromResult<Results<RedirectHttpResult, BadRequest>>(TypedResults.Redirect(target));
    }
}
