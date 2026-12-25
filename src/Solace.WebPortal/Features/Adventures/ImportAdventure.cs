using System.IO.Compression;
using System.Text.Json;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.Buildplate.Model;
using Solace.BuildplateImporter;
using Solace.Db.Earth;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Solace.WebPortal.Common;

namespace Solace.WebPortal.Features.Adventures;

[Handler]
[MapPost("import")]
[MapGroup<AdventuresGroup>]
[Authorize(Policy = Permissions.ManageBuildplates)]
public sealed partial class ImportAdventure(
    EarthDbContext earthDb,
    EventBusClient eventBus,
    ObjectStoreClient objectStore,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<ImportAdventure> logger
)
{
    private static readonly JsonSerializerOptions MetadataJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public sealed record Command
    {
        public required IFormFile File { get; init; }
    }

    private async ValueTask<Results<Ok, BadRequest<string>, InternalServerError<string>>> HandleAsync(
        Command command,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!Path.GetExtension(command.File.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return TypedResults.BadRequest("Adventure import requires a .zip file.");
            }

            await using var importer = new Importer(earthDb, eventBus, objectStore, logger, timeProvider)
            {
                OwnsEarthDb = true,
                OwnsEventBusClient = false,
                OwnsObjectStoreClient = false,
            };

            var rawName = Path.GetFileNameWithoutExtension(command.File.FileName);
            var id = Guid.TryParse(rawName, out var parsedId) ? parsedId : Guid.CreateVersion7();
            var displayName = string.IsNullOrWhiteSpace(rawName) ? "Imported Adventure" : rawName;
            var fixUpBuildplates = configuration.GetValue<bool>("FixUpBuildplatesOnImport", false);

            using var memoryStream = new MemoryStream();
            await command.File.CopyToAsync(memoryStream, cancellationToken);
            memoryStream.Position = 0;

            var rarity = AdventureRarity.COMMON;
            var encounterType = AdventureEncounterType.SHORT_4X4_HOSTILE;
            var mapIcon = "genoa:adventure_generic_map";
            var blocksPerMeter = 1;
            var weight = 10;
            var chestRarity = AdventureRarity.COMMON;

            using (var zip = new ZipArchive(memoryStream, ZipArchiveMode.Read, leaveOpen: true))
            {
                var metaEntry = zip.GetEntry("buildplate_metadata.json");
                if (metaEntry is not null)
                {
                    await using var metaStream = metaEntry.Open();
                    var metadata = await JsonSerializer.DeserializeAsync<BuildplateMetadataV2>(metaStream, MetadataJsonOptions, cancellationToken);
                    if (metadata is not null)
                    {
                        if (!string.IsNullOrWhiteSpace(metadata.Name))
                        {
                            displayName = metadata.Name;
                        }

                        if (metadata.Adventure is { } adventure)
                        {
                            rarity = adventure.Rarity;
                            encounterType = adventure.EncounterType;
                            if (!string.IsNullOrWhiteSpace(adventure.MapIcon))
                            {
                                mapIcon = adventure.MapIcon;
                            }

                            if (adventure.BlocksPerMeter > 0)
                            {
                                blocksPerMeter = adventure.BlocksPerMeter;
                            }

                            if (adventure.Weight > 0)
                            {
                                weight = adventure.Weight;
                            }

                            chestRarity = adventure.ChestRarity ?? adventure.Rarity;
                        }
                    }
                }
            }

            memoryStream.Position = 0;
            var imported = await importer.ImportAdventureBuildplateAsync(
                id,
                displayName,
                rarity,
                encounterType,
                mapIcon,
                blocksPerMeter,
                weight,
                chestRarity,
                memoryStream,
                fixUpBuildplate: fixUpBuildplates,
                overwrite: true,
                cancellationToken: cancellationToken);

            return imported is not null
                ? TypedResults.Ok()
                : TypedResults.InternalServerError("Failed to import adventure zip.");
        }
        catch (Exception exception)
        {
            LogFailedToImportAdventure(exception);
            return TypedResults.InternalServerError("An error occurred while importing the adventure.");
        }
    }

    [LoggerMessage(Level = LogLevel.Error)]
    private partial void LogFailedToImportAdventure(Exception exception);
}
