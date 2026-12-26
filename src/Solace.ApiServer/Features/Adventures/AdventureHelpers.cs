using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Tappables;
using Solace.Buildplate.Model;
using Solace.Db.Earth.Models.Global;

namespace Solace.ApiServer.Features.Adventures;

internal static class AdventureHelpers
{
    public static EncounterBuildplateEF PickWeighted(List<EncounterBuildplateEF> candidates)
    {
        var totalWeight = candidates.Sum(candidate => int.Max(1, candidate.Weight));
        var roll = Random.Shared.Next(0, totalWeight);
        var cumulative = 0;
        foreach (var candidate in candidates)
        {
            cumulative += int.Max(1, candidate.Weight);

            if (roll < cumulative)
            {
                return candidate;
            }
        }

        return candidates[^1];
    }

    public static ActiveLocationEncounterMetadata.EncounterTypeE ToApiEncounterType(AdventureEncounterType encounterType)
        => encounterType switch
        {
            AdventureEncounterType.NONE => ActiveLocationEncounterMetadata.EncounterTypeE.NONE,
            AdventureEncounterType.SHORT_4X4_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_4X4_PEACEFUL,
            AdventureEncounterType.SHORT_4X4_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_4X4_HOSTILE,
            AdventureEncounterType.SHORT_8X8_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_8X8_PEACEFUL,
            AdventureEncounterType.SHORT_8X8_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_8X8_HOSTILE,
            AdventureEncounterType.SHORT_16X16_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_16X16_PEACEFUL,
            AdventureEncounterType.SHORT_16X16_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_16X16_HOSTILE,
            AdventureEncounterType.TALL_4X4_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_4X4_PEACEFUL,
            AdventureEncounterType.TALL_4X4_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_4X4_HOSTILE,
            AdventureEncounterType.TALL_8X8_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_8X8_PEACEFUL,
            AdventureEncounterType.TALL_8X8_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_8X8_HOSTILE,
            AdventureEncounterType.TALL_16X16_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_16X16_PEACEFUL,
            AdventureEncounterType.TALL_16X16_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_16X16_HOSTILE,
            _ => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_8X8_HOSTILE,
        };
}
