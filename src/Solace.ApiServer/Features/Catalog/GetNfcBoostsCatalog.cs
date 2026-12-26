using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Solace.ApiServer.Types.Catalog;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Utils;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Catalog;

[Handler]
[MapGet("products/catalog")]
[MapGroup<ApiV1Group>]
internal static partial class GetNfcBoostsCatalog
{
    internal readonly record struct Query;

    private static ValueTask<EarthApiResponse<NFCBoost[]>> HandleAsync(
        Query query,
        StaticDataProvider staticData,
        CancellationToken cancellationToken)
    {
        _ = (query, cancellationToken);
        return ValueTask.FromResult(new EarthApiResponse<NFCBoost[]>(MakeNFCBoostsCatalogApiResponse(staticData.Catalog)));
    }

    private static NFCBoost[] MakeNFCBoostsCatalogApiResponse(Solace.StaticData.Catalog catalog)
        => [.. catalog.NfcBoostsCatalog.MiniFigs.Values.Select(miniFig => new NFCBoost(
            miniFig.Id,
            miniFig.Name,
            "NfcMiniFig",
            new Types.Common.Rewards(
                miniFig.Rewards.Rubies,
                miniFig.Rewards.ExperiencePoints,
                miniFig.Rewards.Level,
                [.. (miniFig.Rewards.Inventory ?? []).Select(item => new Types.Common.RewardsItem(item.Id, item.Amount))],
                miniFig.Rewards.Buildplates ?? [],
                [.. (miniFig.Rewards.Challenges ?? []).Select(challenge => new Types.Common.RewardsChallenge(Rarity.COMMON, challenge.Id))],
                miniFig.Rewards.PersonaItems ?? [],
                [.. (miniFig.Rewards.UtilityBlocks ?? []).Select(_ => new Types.Common.RewardsUtilityBlock())]
            ),
            new BoostMetadata(
                miniFig.BoostMetadata.Name,
                "MiniFig",
                miniFig.BoostMetadata.Attribute,
                miniFig.BoostMetadata.CanBeDeactivated,
                miniFig.BoostMetadata.CanBeRemoved,
                miniFig.BoostMetadata.ActiveDuration,
                miniFig.BoostMetadata.Additive,
                miniFig.BoostMetadata.Level,
                [.. miniFig.BoostMetadata.Effects.Select(effect => new Effect(
                    effect.Type,
                    effect.Duration,
                    effect.Value is null ? null : (int)double.Round(effect.Value.Value),
                    effect.Unit,
                    effect.Targets,
                    effect.Items,
                    effect.ItemScenarios,
                    effect.Activation,
                    effect.ModifiesType
                ))],
                miniFig.BoostMetadata.Scenario,
                miniFig.BoostMetadata.Cooldown
            ),
            miniFig.Deprecated,
            miniFig.ToolsVersion
        ))];
}
