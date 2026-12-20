using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.ObjectStore.Client;
using Solace.StaticData;
using Effect = Solace.ApiServer.Types.Common.Effect;
using Microsoft.EntityFrameworkCore;
using Solace.Common;

namespace Solace.ApiServer.Controllers;

[Authorize]
[ApiVersion("1.1")]
[Route("1/api/v{version:apiVersion}")]
internal sealed partial class BoostsController : SolaceControllerBase
{
    private static readonly TimeSpan DefaultMiniFigCooldown = TimeSpan.FromHours(18);

    private readonly EarthDbContext _earthDb;
    private readonly StaticDataProvider _staticData;
    private readonly Catalog _catalog;
    private readonly ObjectStoreClient _objectStore;
    private readonly ChallengeService _challengeService;
    private readonly ILogger<BoostsController> _logger;

    public BoostsController(EarthDbContext earthDB, StaticDataProvider staticData, ObjectStoreClient objectStore, ChallengeService challengeService, ILogger<BoostsController> logger)
    {
        _earthDb = earthDB;
        _staticData = staticData;
        _catalog = staticData.Catalog;
        _objectStore = objectStore;
        _challengeService = challengeService;
        _logger = logger;
    }

    [HttpGet("boosts")]
    public async Task<Results<Ok<EarthApiResponse<Types.Boost.Boosts>>, BadRequest>> GetBoosts(CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = HttpContext.GetTimestamp();

        // I know this is ugly, we're making changes to the database in response to a GET request, but if we don't then the client won't correctly update the player health bar in the UI

        var boosts = await _earthDb.Boosts
            .AsNoTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var profileHealth = await _earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var results = new ResultsEF.Builder();

        if (PruneBoostsAndUpdateProfile(boosts, ref profileHealth, requestStartedOn, _catalog))
        {
            await _earthDb.Profiles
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

            var item = _catalog.ItemsCatalog.GetItem(activeBoost.ItemId);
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

            if (_catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(activeMiniFig.ProductId, out var nfcBoost))
            {
                miniFigs[index] = new Types.Boost.Boosts.MiniFig(
                    true,
                    nfcBoost.Id,
                    activeMiniFig.InstanceId,
                    TimeFormatter.FormatTime(activeMiniFig.StartTime + activeMiniFig.Duration)
                );
            }
        }

        var activeBoostsWithInfo = Common.Utils.BoostUtils.GetActiveBoostsWithInfo(boosts, requestStartedOn, _catalog);

        LinkedList<Types.Boost.Boosts.ActiveEffect> activeEffects = [];
        LinkedList<Types.Boost.Boosts.ScenarioBoost> triggeredOnDeathBoosts = [];
        foreach (var activeBoostInfo in activeBoostsWithInfo)
        {
            if (!activeBoostInfo.BoostInfo.TriggeredOnDeath)
            {
                foreach (var effect in activeBoostInfo.BoostInfo.Effects)
                {
                    if (effect.Activation != Catalog.ItemsCatalogR.Item.BoostEffectActivation.TIMED)
                    {
                        LogUnexpectedBoostActivation(activeBoostInfo.ItemId, effect.Activation);
                        continue;
                    }

                    activeEffects.AddLast(new Types.Boost.Boosts.ActiveEffect(BoostUtils.BoostEffectToApiResponse(effect, activeBoostInfo.Duration), TimeFormatter.FormatTime(activeBoostInfo.EndTime)));
                }
            }
            else
            {
                var effects = new List<Effect>(activeBoostInfo.BoostInfo.Effects.Length);
                foreach (var effect in activeBoostInfo.BoostInfo.Effects)
                {
                    if (effect.Activation is not Catalog.ItemsCatalogR.Item.BoostEffectActivation.TRIGGERED)
                    {
                        LogUnexpectedBoostActivation(activeBoostInfo.ItemId, effect.Activation);
                        continue;
                    }

                    effects.Add(BoostUtils.BoostEffectToApiResponse(effect, activeBoostInfo.Duration));
                }

                triggeredOnDeathBoosts.AddLast(new Types.Boost.Boosts.ScenarioBoost(true, activeBoostInfo.InstanceId, [.. effects], TimeFormatter.FormatTime(activeBoostInfo.EndTime)));
            }
        }

        Dictionary<string, Types.Boost.Boosts.ScenarioBoost[]> scenarioBoosts = [with(StringComparer.Ordinal)];
        if (triggeredOnDeathBoosts.Count > 0)
        {
            scenarioBoosts["death"] = [.. triggeredOnDeathBoosts];
        }

        var statModiferValues = Common.Utils.BoostUtils.GetActiveStatModifiers(boosts, requestStartedOn, _catalog);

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
                statModiferValues.TappableInteractionRadiusExtraMeters > 0 ? statModiferValues.TappableInteractionRadiusExtraMeters + TappablesManager.BASE_TAPPABLE_INTERACTION_RADIUS_METERS : null,
                null,
                null,
                statModiferValues.AttackMultiplier > 0 ? statModiferValues.AttackMultiplier + 100 : null,
                statModiferValues.DefenseMultiplier > 0 ? statModiferValues.DefenseMultiplier + 100 : null,
                statModiferValues.MiningSpeedMultiplier > 0 ? statModiferValues.MiningSpeedMultiplier + 100 : null,
                statModiferValues.MaxPlayerHealthMultiplier > 0 ? 20 * statModiferValues.MaxPlayerHealthMultiplier / 100 + 20 : 20,
                statModiferValues.CraftingSpeedMultiplier > 0 ? statModiferValues.CraftingSpeedMultiplier / 100 + 1 : null,
                statModiferValues.SmeltingSpeedMultiplier > 0 ? statModiferValues.SmeltingSpeedMultiplier / 100 + 1 : null,
                statModiferValues.FoodMultiplier > 0 ? (statModiferValues.FoodMultiplier + 100) / 100f : null
            ),
            miniFigRecords,
            activeBoostsWithInfo.Count != 0 ? TimeFormatter.FormatTime(activeBoostsWithInfo.Min(activeBoostInfo => activeBoostInfo.EndTime)) : null
        );

        return TypedResults.Ok(new EarthApiResponse<Types.Boost.Boosts>(boostsResponse, new EarthUpdatesResponse(await results.BuildAsync(_earthDb, accountId, cancellationToken))));
    }

    [HttpPost("boosts/potions/{itemId}/activate")]
    public async Task<Results<Ok<EarthApiResponse>, BadRequest>> ActivateBoost(Guid itemId, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = HttpContext.GetTimestamp();

        var item = _catalog.ItemsCatalog.GetItem(itemId);

        if (item is null || item.BoostInfo is null || item.BoostInfo.Type is not Catalog.ItemsCatalogR.Item.BoostInfoType.POTION)
        {
            return TypedResults.BadRequest();
        }

        var boosts = await _earthDb.Boosts
            .AsTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var profileHealth = await _earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var profileChanged = false;

        if (PruneBoostsAndUpdateProfile(boosts, ref profileHealth, requestStartedOn, _catalog))
        {
            await _earthDb.Profiles
                .Where(profile => profile.Id == accountId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);

            profileChanged = true;
        }

        var targetIndex = -1;
        var extendExisting = false;
        var newLevel = item.BoostInfo.Level ?? 0;

        for (var index = 0; index < boosts.ActiveBoosts.Length; index++)
        {
            var existingBoost = boosts.ActiveBoosts[index];
            if (existingBoost is null)
            {
                if (targetIndex is -1)
                {
                    targetIndex = index;
                }

                continue;
            }

            var existingItem = _catalog.ItemsCatalog.GetItem(existingBoost.ItemId);
            if (existingItem?.BoostInfo is null || !string.Equals(existingItem.BoostInfo.Name, item.BoostInfo.Name, StringComparison.Ordinal))
            {
                continue;
            }

            var existingLevel = existingItem.BoostInfo.Level ?? 0;
            if (newLevel < existingLevel)
            {
                return TypedResults.Ok(EarthApiResponse.Default);
            }

            targetIndex = index;
            extendExisting = newLevel == existingLevel;
            break;
        }

        if (targetIndex is -1)
        {
            return TypedResults.Ok(EarthApiResponse.Default);
        }

        var results = new ResultsEF.Builder();

        if (!await InventoryUtils.TakeStackableItemsAsync(_earthDb, results, accountId, itemId, 1, cancellationToken))
        {
            return TypedResults.Ok(EarthApiResponse.Default);
        }

        var duration = TimeSpan.FromMilliseconds(item.BoostInfo.Duration);

        if (extendExisting)
        {
            var existingBoost = boosts.ActiveBoosts[targetIndex];
            Debug.Assert(existingBoost is not null);

            boosts.ActiveBoosts[targetIndex] = existingBoost with { Duration = existingBoost.Duration + duration };
        }
        else
        {
            boosts.ActiveBoosts[targetIndex] = new BoostsEF.ActiveBoost(Guid.NewGuid(), itemId, requestStartedOn, duration);
            if (item.BoostInfo.Effects.Any(effect => effect.Type is Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH))
            {
                // TODO: determine if we should add new player health straight away
                profileChanged = true;
            }
        }

        await ActivityLogUtils.AddEntryAsync(_earthDb, results, accountId, new BoostActivatedEntryEF(accountId, requestStartedOn, itemId), cancellationToken);

        await _earthDb.SaveChangesAsync(cancellationToken);

        await _challengeService.TrackObjectiveProgressAsync(_earthDb, accountId, ObjectiveTypeEF.UseBoost, itemId, 1, results, cancellationToken);

        results.Inventory();
        results.Boosts();

        results.Profile(profileChanged);

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(_earthDb, accountId, cancellationToken))));
    }

    [HttpPost("boosts/minifigs/{productId}/{id}/activate")]
    public async Task<Results<Ok<EarthApiResponse<Types.Boost.BoostActivationResult>>, BadRequest>> ActivateMiniFig(string productId, string id, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        if (string.IsNullOrWhiteSpace(productId) || string.IsNullOrWhiteSpace(id))
        {
            return TypedResults.BadRequest();
        }

        if (!_catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(productId, out var miniFig) || miniFig is null || miniFig.BoostMetadata is null || miniFig.Deprecated)
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = HttpContext.GetTimestamp();

        var duration = TimeSpan.Zero;
        if (!string.IsNullOrEmpty(miniFig.BoostMetadata.ActiveDuration) && TimeSpan.TryParse(miniFig.BoostMetadata.ActiveDuration, out var parsedActiveDuration))
        {
            duration = parsedActiveDuration;
        }
        else if (miniFig.BoostMetadata.Effects.FirstOrDefault(e => !string.IsNullOrEmpty(e.Duration)) is { } effectWithDuration && TimeSpan.TryParse(effectWithDuration.Duration, out var parsedEffectDuration))
        {
            duration = parsedEffectDuration;
        }

        if (duration <= TimeSpan.Zero)
        {
            return TypedResults.BadRequest();
        }

        var cooldown = !string.IsNullOrEmpty(miniFig.BoostMetadata.Cooldown)
            && TimeSpan.TryParse(miniFig.BoostMetadata.Cooldown, out var parsedCooldown)
            && parsedCooldown > TimeSpan.Zero
            ? parsedCooldown
            : DefaultMiniFigCooldown;

        var boosts = await _earthDb.Boosts
            .AsTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var profileHealth = await _earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var profileChanged = false;

        if (PruneBoostsAndUpdateProfile(boosts, ref profileHealth, requestStartedOn, _catalog))
        {
            await _earthDb.Profiles
                .Where(profile => profile.Id == accountId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);

            profileChanged = true;
        }

        if (boosts.MiniFigRecords.TryGetValue(productId, out var existingProductRecords)
            && existingProductRecords.TryGetValue(id, out var existingRecord)
            && existingRecord.NextActivation > requestStartedOn)
        {
            return TypedResults.Ok(new EarthApiResponse<Types.Boost.BoostActivationResult>(new(null)));
        }

        var targetIndex = -1;
        var extendExisting = false;
        var newLevel = miniFig.BoostMetadata.Level ?? 0;

        for (var index = 0; index < boosts.ActiveMiniFigs.Length; index++)
        {
            var existingMiniFigSlot = boosts.ActiveMiniFigs[index];
            if (existingMiniFigSlot is null)
            {
                if (targetIndex is -1)
                {
                    targetIndex = index;
                }

                continue;
            }

            if (!_catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(existingMiniFigSlot.ProductId, out var existingMiniFig)
                || existingMiniFig.BoostMetadata is null
                || !string.Equals(existingMiniFig.BoostMetadata.Name, miniFig.BoostMetadata.Name, StringComparison.Ordinal))
            {
                continue;
            }

            var existingLevel = existingMiniFig.BoostMetadata.Level ?? 0;
            if (newLevel < existingLevel)
            {
                return TypedResults.Ok(new EarthApiResponse<Types.Boost.BoostActivationResult>(new(null)));
            }

            targetIndex = index;
            extendExisting = newLevel == existingLevel;
            break;
        }

        if (targetIndex is -1)
        {
            return TypedResults.Ok(new EarthApiResponse<Types.Boost.BoostActivationResult>(new(null)));
        }

        if (extendExisting)
        {
            var existingMiniFigSlot = boosts.ActiveMiniFigs[targetIndex];
            Debug.Assert(existingMiniFigSlot is not null);

            boosts.ActiveMiniFigs[targetIndex] = existingMiniFigSlot with { Duration = existingMiniFigSlot.Duration + duration };
        }
        else
        {
            boosts.ActiveMiniFigs[targetIndex] = new BoostsEF.ActiveMiniFig(Guid.NewGuid(), productId, requestStartedOn, duration);
            if (Common.Utils.BoostUtils.TryCreateMiniFigBoostInfo(miniFig)?.Effects.Any(effect => effect.Type is Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH) is true)
            {
                // TODO: determine if we should add new player health straight away
                profileChanged = true;
            }
        }

        var isFirstScanOfType = !boosts.MiniFigRecords.TryGetValue(productId, out var productRecords) || productRecords.Count is 0;
        if (productRecords is null)
        {
            productRecords = [with(StringComparer.Ordinal)];
            boosts.MiniFigRecords[productId] = productRecords;
        }

        productRecords[id] = new BoostsEF.MiniFigRecord(requestStartedOn, requestStartedOn + cooldown);

        var results = new ResultsEF.Builder();

        var itemId = MiniFigIdTranslator.ToGuid(productId);
        await ActivityLogUtils.AddEntryAsync(_earthDb, results, accountId, new BoostMiniActivatedEntryEF(accountId, requestStartedOn, itemId), cancellationToken);

        await _earthDb.SaveChangesAsync(cancellationToken);

        Types.Common.Rewards? activationRewards = null;
        if (isFirstScanOfType && TryCreateMiniFigRewards(miniFig.Rewards) is { } firstScanRewards)
        {
            await firstScanRewards.ToRedeemQueryAsync(
                _earthDb,
                results,
                _objectStore,
                accountId,
                requestStartedOn,
                _staticData,
                _challengeService,
                cancellationToken: cancellationToken);
            activationRewards = firstScanRewards.ToApiResponse();
        }

        await _challengeService.TrackObjectiveProgressAsync(_earthDb, accountId, ObjectiveTypeEF.UseBoost, itemId, 1, results, cancellationToken);

        results.Boosts();
        results.Profile(profileChanged);

        return TypedResults.Ok(new EarthApiResponse<Types.Boost.BoostActivationResult>(new(activationRewards), new EarthUpdatesResponse(await results.BuildAsync(_earthDb, accountId, cancellationToken))));
    }

    private static Rewards? TryCreateMiniFigRewards(Catalog.NFCBoostsCatalogR.Rewards? staticRewards)
    {
        if (staticRewards is null)
        {
            return null;
        }

        var hasAny = staticRewards.Rubies is > 0
            || staticRewards.ExperiencePoints is > 0
            || staticRewards.Inventory is { Length: > 0 }
            || staticRewards.Buildplates is { Length: > 0 }
            || staticRewards.PersonaItems is { Length: > 0 };

        if (!hasAny)
        {
            return null;
        }

        var rewards = new Rewards();
        if (staticRewards.Rubies is > 0)
        {
            rewards.AddRubies(staticRewards.Rubies.Value);
        }

        if (staticRewards.ExperiencePoints is > 0)
        {
            rewards.AddExperiencePoints(staticRewards.ExperiencePoints.Value);
        }

        if (staticRewards.Inventory is not null)
        {
            foreach (var item in staticRewards.Inventory)
            {
                rewards.AddItem(item.Id, item.Amount);
            }
        }

        if (staticRewards.Buildplates is not null)
        {
            foreach (var buildplateId in staticRewards.Buildplates)
            {
                rewards.AddBuildplate(buildplateId);
            }
        }

        if (staticRewards.PersonaItems is not null)
        {
            foreach (var personaItemId in staticRewards.PersonaItems)
            {
                rewards.AddPersonaItem(personaItemId);
            }
        }

        return rewards;
    }

    [HttpDelete("boosts/{instanceId}")]
    public async Task<Results<Ok<EarthApiResponse>, BadRequest>> DeactivateBoost(Guid instanceId, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = HttpContext.GetTimestamp();

        var boosts = await _earthDb.Boosts
            .AsTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var profileHealth = await _earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var profileChanged = false;

        if (PruneBoostsAndUpdateProfile(boosts, ref profileHealth, requestStartedOn, _catalog))
        {
            await _earthDb.Profiles
                .Where(profile => profile.Id == accountId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);

            profileChanged = true;
        }

        var removedHealthBoost = false;

        var activeBoost = boosts.Get(instanceId);
        if (activeBoost is not null)
        {
            var item = _catalog.ItemsCatalog.GetItem(activeBoost.ItemId);
            if (item?.BoostInfo is null || !item.BoostInfo.CanBeRemoved)
            {
                return TypedResults.Ok(EarthApiResponse.Default);
            }

            for (var index = 0; index < boosts.ActiveBoosts.Length; index++)
            {
                var boost = boosts.ActiveBoosts[index];

                if (boost is not null && boost.InstanceId == instanceId)
                {
                    boosts.ActiveBoosts[index] = null;
                }
            }

            removedHealthBoost = item.BoostInfo.Effects.Any(effect => effect.Type is Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH);
        }
        else
        {
            var activeMiniFig = boosts.GetMiniFig(instanceId);
            if (activeMiniFig is null)
            {
                return TypedResults.Ok(EarthApiResponse.Default);
            }

            if (!_catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(activeMiniFig.ProductId, out var nfcBoost)
                || nfcBoost.BoostMetadata is null
                || !nfcBoost.BoostMetadata.CanBeRemoved)
            {
                return TypedResults.Ok(EarthApiResponse.Default);
            }

            for (var index = 0; index < boosts.ActiveMiniFigs.Length; index++)
            {
                var miniFig = boosts.ActiveMiniFigs[index];

                if (miniFig is not null && miniFig.InstanceId == instanceId)
                {
                    boosts.ActiveMiniFigs[index] = null;
                }
            }

            removedHealthBoost = Common.Utils.BoostUtils.TryCreateMiniFigBoostInfo(nfcBoost)?.Effects.Any(effect => effect.Type is Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH) == true;
        }

        if (removedHealthBoost)
        {
            profileChanged = true;
            var maxPlayerHealth = Common.Utils.BoostUtils.GetMaxPlayerHealth(boosts, requestStartedOn, _catalog);
            if (profileHealth > maxPlayerHealth)
            {
                profileHealth = maxPlayerHealth;

                await _earthDb.Profiles
                    .Where(profile => profile.Id == accountId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);
            }
        }

        await _earthDb.SaveChangesAsync(cancellationToken);

        var results = new ResultsEF.Builder()
            .Boosts()
            .Profile(profileChanged);

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(_earthDb, accountId, cancellationToken))));
    }

    private static bool PruneBoostsAndUpdateProfile(BoostsEF boosts, ref int profilehealth, DateTimeOffset currentTime, Catalog catalog)
    {
        var profileChanged = false;
        var prunedBoosts = boosts.Prune(currentTime).ToList();
        var prunedMiniFigs = boosts.PruneMiniFigs(currentTime).ToList();

        if (prunedBoosts.Any(activeBoost =>
        {
            var item = catalog.ItemsCatalog.GetItem(activeBoost.ItemId);
            return item?.BoostInfo?.Effects.Any(effect => effect.Type is Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH) == true;
        })
        || prunedMiniFigs.Any(activeMiniFig =>
            catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(activeMiniFig.ProductId, out var nfcBoost)
            && Common.Utils.BoostUtils.TryCreateMiniFigBoostInfo(nfcBoost)?.Effects.Any(effect => effect.Type is Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH) == true))
        {
            profileChanged = true;
        }

        var maxPlayerHealth = Common.Utils.BoostUtils.GetMaxPlayerHealth(boosts, currentTime, catalog);
        if (profilehealth > maxPlayerHealth)
        {
            profilehealth = maxPlayerHealth;
            profileChanged = true;
        }

        return profileChanged;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Active boost {ItemId} has effect with activation {ActivationType}")]
    private partial void LogUnexpectedBoostActivation(Guid ItemId, Catalog.ItemsCatalogR.Item.BoostEffectActivation ActivationType);
}
