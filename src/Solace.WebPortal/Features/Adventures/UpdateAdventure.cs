using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.Buildplate.Model;
using Solace.Db.Earth;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Adventures;

namespace Solace.WebPortal.Features.Adventures;

[Handler]
[MapPut("{id}")]
[MapGroup<AdventuresGroup>]
[Authorize(Policy = Permissions.ManageBuildplates)]
public static partial class UpdateAdventure
{
    private static async ValueTask<Results<NotFound, BadRequest<string>, NoContent>> HandleAsync(
        UpdateAdventureCommand command,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        var adventure = await earthDb.EncounterBuildplates.FirstOrDefaultAsync(encounter => encounter.Id == command.Id, cancellationToken);
        if (adventure is null)
        {
            return TypedResults.NotFound();
        }

        var name = command.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return TypedResults.BadRequest("Name cannot be empty.");
        }

        if (!Enum.IsDefined(command.Rarity))
        {
            return TypedResults.BadRequest($"Invalid rarity '{command.Rarity}'.");
        }

        if (!Enum.IsDefined(command.EncounterType))
        {
            return TypedResults.BadRequest($"Invalid encounter type '{command.EncounterType}'.");
        }

        if (!Enum.IsDefined(command.ChestRarity))
        {
            return TypedResults.BadRequest($"Invalid chest rarity '{command.ChestRarity}'.");
        }

        adventure.Name = name;
        adventure.Rarity = (AdventureRarity)command.Rarity;
        adventure.EncounterType = (AdventureEncounterType)command.EncounterType;
        adventure.ChestRarity = (AdventureRarity)command.ChestRarity;
        adventure.Weight = int.Max(1, command.Weight);
        adventure.BlocksPerMeter = int.Clamp(command.BlocksPerMeter, 1, 100);
        adventure.Night = command.IsNight;

        await earthDb.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
