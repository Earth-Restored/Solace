using Effect = Solace.ApiServer.Types.Common.Effect;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Boosts;

[Handler]
[MapGet("boosts")]
[MapGroup<ApiV1Group>]
internal sealed partial class GetBoosts(
    EarthDbContext earthDb,
    StaticDataProvider staticData,
    ILogger<GetBoosts> logger)
{
    internal readonly record struct Query(HttpContext HttpContext);

    private async ValueTask<Results<Ok<EarthApiResponse<Types.Boost.Boosts>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = query.HttpContext.GetTimestamp();
        var catalog = staticData.Catalog;

        var boosts = await earthDb.Boosts
            .AsNoTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var profileHealth = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var results = new ResultsEF.Builder();

        if (BoostsHelpers.PruneBoostsAndUpdateProfile(boosts, ref profileHealth, requestStartedOn, catalog))
        {
            await earthDb.Profiles
                .Where(profile => profile.Id == accountId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);

            results.Profile();
        }

        var potions = new Types.Boost.Boosts.Potion?[5];
        for (var index = 0; index < boosts.ActiveBoosts.Length && index < 5; index++)
        {
            var activeBoost = boosts.ActiveBoosts[index];
            if (activeBoost is null)
            {
                continue;
            }

            var item = catalog.ItemsCatalog.GetItem(activeBoost.ItemId);
            if (item?.BoostInfo is not null)
            {
                potions[index] = new Types.Boost.Boosts.Potion(
                    true,
                    activeBoost.ItemId,
                    activeBoost.InstanceId,
                    TimeFormatter.FormatTime(activeBoost.StartTime + activeBoost.Duration)
                );
            }
        }

        var miniFigs = new Types.Boost.Boosts.MiniFig?[5];
        for (var index = 0; index < boosts.ActiveMiniFigs.Length && index < 5; index++)
        {
            var activeMiniFig = boosts.ActiveMiniFigs[index];
            if (activeMiniFig is null)
            {
                continue;
            }

            if (catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(activeMiniFig.ProductId, out var nfcBoost))
            {
                miniFigs[index] = new Types.Boost.Boosts.MiniFig(
                    true,
                    nfcBoost.Id,
                    activeMiniFig.InstanceId,
                    TimeFormatter.FormatTime(activeMiniFig.StartTime + activeMiniFig.Duration)
                );
            }
        }

        var activeBoostsWithInfo = Common.Utils.BoostUtils.GetActiveBoostsWithInfo(boosts, requestStartedOn, catalog);

        List<Types.Boost.Boosts.ActiveEffect> activeEffects = [];
        List<Types.Boost.Boosts.ScenarioBoost> triggeredOnDeathBoosts = [];
        foreach (var activeBoostInfo in activeBoostsWithInfo)
        {
            if (!activeBoostInfo.BoostInfo.TriggeredOnDeath)
            {
                foreach (var effect in activeBoostInfo.BoostInfo.Effects)
                {
                    if (effect.Activation != StaticData.Catalog.ItemsCatalogR.Item.BoostEffectActivation.TIMED)
                    {
                        LogUnexpectedBoostActivation(logger, activeBoostInfo.ItemId, effect.Activation);
                        continue;
                    }

                    activeEffects.Add(new Types.Boost.Boosts.ActiveEffect(BoostUtils.BoostEffectToApiResponse(effect, activeBoostInfo.Duration), TimeFormatter.FormatTime(activeBoostInfo.EndTime)));
                }
            }
            else
            {
                var effects = new List<Effect>(activeBoostInfo.BoostInfo.Effects.Length);
                foreach (var effect in activeBoostInfo.BoostInfo.Effects)
                {
                    if (effect.Activation is not StaticData.Catalog.ItemsCatalogR.Item.BoostEffectActivation.TRIGGERED)
                    {
                        LogUnexpectedBoostActivation(logger, activeBoostInfo.ItemId, effect.Activation);
                        continue;
                    }

                    effects.Add(BoostUtils.BoostEffectToApiResponse(effect, activeBoostInfo.Duration));
                }

                triggeredOnDeathBoosts.Add(new Types.Boost.Boosts.ScenarioBoost(true, activeBoostInfo.InstanceId, [.. effects], TimeFormatter.FormatTime(activeBoostInfo.EndTime)));
            }
        }

        Dictionary<string, Types.Boost.Boosts.ScenarioBoost[]> scenarioBoosts = [with(StringComparer.Ordinal)];
        if (triggeredOnDeathBoosts.Count > 0)
        {
            scenarioBoosts["death"] = [.. triggeredOnDeathBoosts];
        }

        var statModifierValues = Common.Utils.BoostUtils.GetActiveStatModifiers(boosts, requestStartedOn, catalog);

        Dictionary<string, Types.Boost.Boosts.MiniFigRecordsR> miniFigRecords = [with(StringComparer.Ordinal)];
        foreach (var (productId, records) in boosts.MiniFigRecords)
        {
            Dictionary<string, Types.Boost.Boosts.MiniFigRecord> productRecords = [with(StringComparer.Ordinal)];
            foreach (var (uniqueId, record) in records)
            {
                productRecords[uniqueId] = new Types.Boost.Boosts.MiniFigRecord(
                    TimeFormatter.FormatTime(record.LastActivated),
                    TimeFormatter.FormatTime(record.NextActivation)
                );
            }

            miniFigRecords[productId] = new Types.Boost.Boosts.MiniFigRecordsR(productRecords);
        }

        var boostsResponse = new Types.Boost.Boosts(
            potions,
            miniFigs,
            [.. activeEffects],
            scenarioBoosts,
            new Types.Boost.Boosts.StatusEffectsR(
                statModifierValues.TappableInteractionRadiusExtraMeters > 0 ? statModifierValues.TappableInteractionRadiusExtraMeters + TappablesManager.BASE_TAPPABLE_INTERACTION_RADIUS_METERS : null,
                null,
                null,
                statModifierValues.AttackMultiplier > 0 ? statModifierValues.AttackMultiplier + 100 : null,
                statModifierValues.DefenseMultiplier > 0 ? statModifierValues.DefenseMultiplier + 100 : null,
                statModifierValues.MiningSpeedMultiplier > 0 ? statModifierValues.MiningSpeedMultiplier + 100 : null,
                statModifierValues.MaxPlayerHealthMultiplier > 0 ? 20 * statModifierValues.MaxPlayerHealthMultiplier / 100 + 20 : 20,
                statModifierValues.CraftingSpeedMultiplier > 0 ? statModifierValues.CraftingSpeedMultiplier / 100 + 1 : null,
                statModifierValues.SmeltingSpeedMultiplier > 0 ? statModifierValues.SmeltingSpeedMultiplier / 100 + 1 : null,
                statModifierValues.FoodMultiplier > 0 ? (statModifierValues.FoodMultiplier + 100) / 100f : null
            ),
            miniFigRecords,
            activeBoostsWithInfo.Count != 0 ? TimeFormatter.FormatTime(activeBoostsWithInfo.Min(activeBoostInfo => activeBoostInfo.EndTime)) : null
        );

        return TypedResults.Ok(new EarthApiResponse<Types.Boost.Boosts>(boostsResponse, new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Active boost {ItemId} has effect with activation {ActivationType}")]
    private static partial void LogUnexpectedBoostActivation(ILogger logger, Guid ItemId, Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectActivation ActivationType);
}
