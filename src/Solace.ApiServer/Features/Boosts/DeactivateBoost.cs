using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Boosts;

[Handler]
[MapDelete("boosts/{instanceId}")]
[MapGroup<ApiV1Group>]
internal static partial class DeactivateBoost
{
    internal readonly record struct Command(Guid InstanceId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();
        var catalog = staticData.Catalog;

        var boosts = await earthDb.Boosts
            .AsTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var profileHealth = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var profileChanged = false;

        if (BoostsHelpers.PruneBoostsAndUpdateProfile(boosts, ref profileHealth, requestStartedOn, catalog))
        {
            await earthDb.Profiles
                .Where(profile => profile.Id == accountId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);

            profileChanged = true;
        }

        var removedHealthBoost = false;

        var activeBoost = boosts.Get(command.InstanceId);
        if (activeBoost is not null)
        {
            var item = catalog.ItemsCatalog.GetItem(activeBoost.ItemId);
            if (item?.BoostInfo is null || !item.BoostInfo.CanBeRemoved)
            {
                return TypedResults.Ok(EarthApiResponse.Default);
            }

            for (var index = 0; index < boosts.ActiveBoosts.Length; index++)
            {
                var boost = boosts.ActiveBoosts[index];

                if (boost is not null && boost.InstanceId == command.InstanceId)
                {
                    boosts.ActiveBoosts[index] = null;
                }
            }

            removedHealthBoost = item.BoostInfo.Effects.Any(effect => effect.Type is Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH);
        }
        else
        {
            var activeMiniFig = boosts.GetMiniFig(command.InstanceId);
            if (activeMiniFig is null)
            {
                return TypedResults.Ok(EarthApiResponse.Default);
            }

            if (!catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(activeMiniFig.ProductId, out var nfcBoost)
                || nfcBoost.BoostMetadata is null
                || !nfcBoost.BoostMetadata.CanBeRemoved)
            {
                return TypedResults.Ok(EarthApiResponse.Default);
            }

            for (var index = 0; index < boosts.ActiveMiniFigs.Length; index++)
            {
                var miniFig = boosts.ActiveMiniFigs[index];

                if (miniFig is not null && miniFig.InstanceId == command.InstanceId)
                {
                    boosts.ActiveMiniFigs[index] = null;
                }
            }

            removedHealthBoost = Common.Utils.BoostUtils.TryCreateMiniFigBoostInfo(nfcBoost)?.Effects.Any(effect => effect.Type is Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH) == true;
        }

        if (removedHealthBoost)
        {
            profileChanged = true;
            var maxPlayerHealth = Common.Utils.BoostUtils.GetMaxPlayerHealth(boosts, requestStartedOn, catalog);
            if (profileHealth > maxPlayerHealth)
            {
                profileHealth = maxPlayerHealth;

                await earthDb.Profiles
                    .Where(profile => profile.Id == accountId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);
            }
        }

        await earthDb.SaveChangesAsync(cancellationToken);

        var results = new ResultsEF.Builder()
            .Boosts()
            .Profile(profileChanged);

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
