using System.Diagnostics;
using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.AuthServer.Features.PlayfabApi.Skins;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.PlayfabApi.Inventory;

[Handler]
[MapPost("inventory/GetInventoryItems")]
[MapGroup<PlayfabApiGroup>]
public sealed partial class GetInventoryItems(
    CryptoSecrets cryptoSecrets,
    SkinPackService skinPackService,
    PlayfabReceiptService receiptService,
    IDbContextFactory<EarthDbContext> earthDbFactory,
    IHttpContextAccessor httpContextAccessor,
    ILogger<GetInventoryItems> logger
)
{
    private const string CreatorId = "301F442C3B63DC20";

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Query(
        ReceiptData? ReceiptData
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record ReceiptData(
        string DeviceId
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record InventoryItem(
        string ItemId,
        string InstanceId,
        string Receipt
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public sealed record Response(
        InventoryItem[] Items,
        string ETag,
        object[] ItemMetadata,
        object[] Subscriptions,
        string? Receipt
    );

    private sealed record ReceiptJwtPayload(
        [property: JsonPropertyName("iss")] string Iss,
        [property: JsonPropertyName("aud")] string Aud,
        [property: JsonPropertyName("Receipt")] ReceiptBody Receipt
    );

    private sealed record ReceiptBody(
        [property: JsonPropertyName("EntityId")] string EntityId,
        [property: JsonPropertyName("Entitlements")] ReceiptEntitlement[] Entitlements
    );

    private sealed record ReceiptEntitlement(
        [property: JsonPropertyName("FriendlyId")] string FriendlyId,
        [property: JsonPropertyName("ContentKey")] string ContentKey,
        [property: JsonPropertyName("CreatorId")] string CreatorId,
        [property: JsonPropertyName("Quantity")] int Quantity,
        [property: JsonPropertyName("InstanceId")] string InstanceId
    );

    private async ValueTask<Results<Ok<OkResponse<Response>>, ForbidHttpResult, BadRequest>> HandleAsync(
        Query query,
        CancellationToken cancellationToken
    )
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        var tokenUnion = PlayfabApiUtils.PlayfabAuth(cryptoSecrets, httpContext.Request, logger);

        if (tokenUnion is not EntityToken token)
        {
            var results = (Results<ForbidHttpResult, BadRequest>)tokenUnion.Value!;
            return results.Result is ForbidHttpResult forbid ? forbid : (BadRequest)results.Result;
        }

        if (!string.IsNullOrEmpty(query.ReceiptData?.DeviceId))
        {
            await using var earthDb = await earthDbFactory.CreateDbContextAsync(cancellationToken);
            var profile = await earthDb.Profiles
                .AsNoTracking()
                .Select(profile => new { profile.Id, profile.SkinImageData, })
                .FirstOrDefaultAsync(profile => profile.Id == token.Id, cancellationToken);

            if (profile?.SkinImageData is not null)
            {
                var packId = skinPackService.ComputePackId(profile.Id, profile.SkinImageData);
                skinPackService.RegisterPack(packId, profile.Id);

                var instanceId = skinPackService.ComputeInstanceId(packId);

                var receiptPayload = new ReceiptJwtPayload(
                    Iss: "https://playfab.com",
                    Aud: "https://playfab.com/B63A0803D3653643/",
                    Receipt: new ReceiptBody(
                        EntityId: $"master_player_account!{token.Id}",
                        Entitlements:
                        [
                            new ReceiptEntitlement(
                                FriendlyId: packId.ToString(),
                                ContentKey: string.Empty,
                                CreatorId: CreatorId,
                                Quantity: 1,
                                InstanceId: instanceId.ToString()
                            ),
                        ]
                    )
                );

                var receiptJwt = receiptService.SignReceiptJwt(receiptPayload);

                return TypedResults.Ok(new OkResponse<Response>(
                    200,
                    "OK",
                    new Response(
                        [
                            new InventoryItem(
                                ItemId: packId.ToString(),
                                InstanceId: instanceId.ToString(),
                                Receipt: receiptJwt
                            ),
                        ],
                        $"1/{packId:N}",
                        [],
                        [],
                        receiptJwt
                    )
                ));
            }
        }

        return TypedResults.Ok(new OkResponse<Response>(
            200,
            "OK",
            new Response(
                [],
                "1/MQ==",
                [],
                [],
                null
            )
        ));
    }
}
