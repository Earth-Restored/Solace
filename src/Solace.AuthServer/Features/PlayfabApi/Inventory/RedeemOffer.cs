using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Solace.AuthServer.Features.PlayfabApi.Inventory;

[Handler]
[MapPost("inventory/redeem")]
[MapGroup<PlayfabApiGroup>]
public static partial class RedeemOffer
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Command(
        MarketplaceData MarketplaceData,
        string TargetMarketplace
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record MarketplaceData(
        string XboxToken,
        [property: JsonPropertyName("userId")] string UserId
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Response(
        RedeemedOffer[] Succeeded,
        object[] Failed
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record RedeemedOffer(
        string OfferId,
        DateTime RedeemTimeStamp,
        Guid MarketplaceTransactionId,
        object[] Items
    );

    private static async ValueTask<Ok<OkResponse<Response>>> HandleAsync(
        Command _,
        CancellationToken cancellationToken
    )
        => TypedResults.Ok(new OkResponse<Response>(
            200,
            "OK",
            new Response(
                [],
                []
            )
        ));
}