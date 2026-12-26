using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Types.Profile;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.Db.Playfab;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;

namespace Solace.ApiServer.Features.Store;

[Handler]
[MapPost("commerce/purchaseV2")]
[MapGroup<ApiV1Group>]
internal sealed partial class PurchaseStoreItemV2(
    EarthDbContext earthDb,
    PlayfabDbContext playfabDb,
    EventBusClient eventBus,
    ObjectStoreClient objectStore,
    TimeProvider timeProvider,
    ILogger<PurchaseStoreItemV2> logger)
{
    internal readonly record struct Command(HttpContext HttpContext);

    private async ValueTask<Results<Ok<EarthApiResponse<SplitRubies>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var request = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.PurchaseItemRequest, cancellationToken);
        if (request is null)
        {
            return TypedResults.BadRequest();
        }

        var rubies = await StoreHelpers.ProcessPurchaseAsync(earthDb, playfabDb, eventBus, objectStore, timeProvider, logger, accountId, request.ItemId, request.ExpectedPurchasePrice, cancellationToken);

        if (rubies is not { } rubiesValue)
        {
            return TypedResults.BadRequest();
        }

        return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new(rubiesValue.Purchased, rubiesValue.Earned)));
    }
}
