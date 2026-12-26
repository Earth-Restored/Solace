using CraftingCalculator = Solace.ApiServer.Utils.CraftingCalculator;
using FinishPrice = Solace.ApiServer.Types.Workshop.FinishPrice;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Utils;
using TimeFormatter = Solace.ApiServer.Utils.TimeFormatter;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapGet("crafting/finish/price")]
[MapGroup<ApiV1Group>]
internal static partial class GetCraftingFinishPrice
{
    internal readonly record struct Query(HttpContext HttpContext);

    private static ValueTask<Results<Ok<EarthApiResponse<FinishPrice>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        if (!query.HttpContext.Request.Query.TryGetValue("remainingTime", out var remainingTimeString))
        {
            return ValueTask.FromResult<Results<Ok<EarthApiResponse<FinishPrice>>, BadRequest>>(TypedResults.BadRequest());
        }

        TimeSpan remainingTime;
        try
        {
            remainingTime = TimeFormatter.ParseDuration(remainingTimeString.ToString());
            if (remainingTime < TimeSpan.Zero)
            {
                return ValueTask.FromResult<Results<Ok<EarthApiResponse<FinishPrice>>, BadRequest>>(TypedResults.BadRequest());
            }
        }
        catch
        {
            return ValueTask.FromResult<Results<Ok<EarthApiResponse<FinishPrice>>, BadRequest>>(TypedResults.BadRequest());
        }

        var finishPrice = CraftingCalculator.CalculateFinishPrice(remainingTime);

        return ValueTask.FromResult<Results<Ok<EarthApiResponse<FinishPrice>>, BadRequest>>(TypedResults.Ok(new EarthApiResponse<FinishPrice>(new(finishPrice.Price, 0, TimeFormatter.FormatDuration(finishPrice.ValidFor)))));
    }
}
