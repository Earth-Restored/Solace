using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.StaticData;
using System.Diagnostics;

namespace Solace.ApiServer.Features.Inventory;

[Handler]
[MapPost("inventory/survival/{itemId}/consume")]
[MapGroup<ApiV1Group>]
internal static partial class ConsumeItem
{
    internal readonly record struct Command(Guid ItemId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();
        var catalog = staticData.Catalog;
        var item = catalog.ItemsCatalog.GetItem(command.ItemId);

        if (item is null || item.ConsumeInfo is null)
        {
            return TypedResults.BadRequest();
        }

        var profileHealth = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var boosts = await earthDb.Boosts
            .AsNoTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var results = new ResultsEF.Builder();

        if (!await InventoryUtils.TakeStackableItemsAsync(earthDb, results, accountId, command.ItemId, 1, cancellationToken))
        {
            return TypedResults.Ok(EarthApiResponse.Default);
        }

        Guid? unlockedReturnItemId = null;
        var returnItemIdNullable = item.ConsumeInfo.ReturnItemId;
        if (returnItemIdNullable is { } returnItemId)
        {
            var returnItem = catalog.ItemsCatalog.GetItem(returnItemId);
            Debug.Assert(returnItem is not null);

            if (returnItem.Stackable)
            {
                await InventoryUtils.AddStackableItemsAsync(earthDb, results, accountId, returnItemId, 1, cancellationToken);
            }
            else
            {
                await InventoryUtils.AddInstanceItemsAsync(earthDb, results, accountId, returnItemId, 1, cancellationToken);
            }

            if (await JournalUtils.AddCollectedItemAsync(earthDb, results, accountId, returnItemId, requestStartedOn, 1, cancellationToken) == 0)
            {
                if (returnItem.JournalEntry is not null)
                {
                    await TokenUtils.AddTokenAsync(earthDb, results, new JournalItemUnlockedTokenEF(accountId, returnItemId), cancellationToken);
                    unlockedReturnItemId = returnItemId;
                }
            }
        }

        var healing = item.ConsumeInfo.Heal;

        var healingMultiplier = Common.Utils.BoostUtils.GetActiveStatModifiers(boosts, requestStartedOn, catalog).FoodMultiplier;
        if (healingMultiplier > 0)
        {
            healing = healing * (healingMultiplier + 100) / 100;
        }

        var maxPlayerHealth = Common.Utils.BoostUtils.GetMaxPlayerHealth(boosts, requestStartedOn, catalog);
        profileHealth += healing;
        if (profileHealth > maxPlayerHealth)
        {
            profileHealth = maxPlayerHealth;
        }

        await earthDb.Profiles
            .Where(profile => profile.Id == accountId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);

        if (unlockedReturnItemId is { } unlockedItemId)
        {
            await challengeService.TrackObjectiveProgressAsync(earthDb, accountId, ObjectiveTypeEF.JournalItemUnlocked, unlockedItemId, 1, results, cancellationToken);
        }

        results
            .Inventory()
            .Journal()
            .Profile();

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
