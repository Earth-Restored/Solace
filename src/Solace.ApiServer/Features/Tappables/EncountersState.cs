using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Types.Tappables;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using System.Text.Json;

namespace Solace.ApiServer.Features.Tappables;

[Handler]
[MapPost("multiplayer/encounters/state")]
[MapGroup<ApiV1Group>]
internal static partial class EncountersState
{
    internal readonly record struct Command(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<Dictionary<Guid, EncounterState>>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        BuildplateInstancesManager buildplateInstancesManager,
        CancellationToken cancellationToken)
    {
        var requestedIds = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.DictionaryStringObject, cancellationToken);

        const int MaxBatchSize = 128;
        if (requestedIds is null)
        {
            return TypedResults.BadRequest();
        }

        var clampedEntries = requestedIds.Take(MaxBatchSize).ToList();

        foreach (var entry in clampedEntries)
        {
            if (entry.Value is not string and not JsonElement { ValueKind: JsonValueKind.String })
            {
                return TypedResults.BadRequest();
            }

            if (!Guid.TryParse(entry.Key, out _))
            {
                return TypedResults.BadRequest();
            }
        }

        var encounterStates = new Dictionary<Guid, EncounterState>();
        foreach (var (encounterIdStr, _) in clampedEntries)
        {
            var encounterId = Guid.Parse(encounterIdStr);
            encounterStates[encounterId] = new EncounterState(
                buildplateInstancesManager.IsEncounterDirty(encounterId)
                    ? EncounterState.ActiveEncounterStateE.DIRTY
                    : EncounterState.ActiveEncounterStateE.PRISTINE
            );
        }

        return TypedResults.Ok(new EarthApiResponse<Dictionary<Guid, EncounterState>>(encounterStates));
    }
}
