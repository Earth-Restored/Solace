using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Solace.AuthServer.Features.Live.Login;

// XAL opens this in a web view on sign out and waits for the redirect back to the app
[Handler]
[MapGet("oauth20_logout.srf")]
[MapGroup<LiveLoginGroup>]
public static partial class OAuthLogout
{
    public sealed record Query
    {
        [FromQuery(Name = "redirect_uri")]
        public string? RedirectUri { get; init; }

        [FromQuery(Name = "state")]
        public string? State { get; init; }
    }

    private static async ValueTask<Results<RedirectHttpResult, BadRequest>> HandleAsync(
        Query query,
        CancellationToken cancellationToken)
    {
        if (query.RedirectUri is null || !query.RedirectUri.StartsWith("ms-xal-", StringComparison.OrdinalIgnoreCase))
        {
            return TypedResults.BadRequest();
        }

        var target = query.State is null
            ? query.RedirectUri
            : $"{query.RedirectUri}?state={Uri.EscapeDataString(query.State)}";

        return TypedResults.Redirect(target);
    }
}
