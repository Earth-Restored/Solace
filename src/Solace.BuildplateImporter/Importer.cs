using System.Text;
using System.Text.Json;
using Solace.Buildplate.Model;
using Solace.Common.Utils;
using Solace.Db.Earth.Models.Global;
using Solace.Db.Earth.Models.Player;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Solace.Db.Earth;
using System.Buffers.Text;
using System.Diagnostics;

namespace Solace.BuildplateImporter;

public sealed partial class Importer : IAsyncDisposable
{
    public readonly EarthDbContext EarthDb;
    public readonly EventBusClient? EventBusClient;
    public readonly ObjectStoreClient ObjectStoreClient;
    public readonly TimeProvider TimeProvider;
    public readonly ILogger Logger;

    public Importer(EarthDbContext earthDB, EventBusClient? eventBusClient, ObjectStoreClient objectStoreClient, ILogger logger, TimeProvider timeProvider)
    {
        EarthDb = earthDB;
        EventBusClient = eventBusClient;
        ObjectStoreClient = objectStoreClient;
        TimeProvider = timeProvider;
        Logger = logger;
    }

    public required bool OwnsEarthDb { get; init; }

    public required bool OwnsEventBusClient { get; init; }

    public required bool OwnsObjectStoreClient { get; init; }

    public async Task<TemplateBuildplateEF?> ImportTemplateAsync(Guid templateId, string name, Stream stream, bool fixUpBuildplate = false, bool overwrite = false, TemplateBuildplateTypeEF type = TemplateBuildplateTypeEF.Other, CancellationToken cancellationToken = default)
    {
        if (fixUpBuildplate)
        {
            if (EventBusClient is null)
            {
                throw new InvalidOperationException($"Cannot fix up buildplate when {nameof(EventBusClient)} has not been provided.");
            }

            await using var sender = await EventBusClient.AddRequestSenderAsync();

            var fixedUpData = await sender.RequestAsync("buildplate-update", "updateBuildplate", stream, cancellationToken);

            if (fixedUpData is null)
            {
                LogBuildplateUpdaterNoResponse();
                return null;
            }

            stream = fixedUpData.Value.Value switch
            {
                string stringData => new MemoryStream(Base64.DecodeFromChars(stringData)),
                ReadOnlyMemory<byte> byteData => new ReadOnlyMemoryStream(byteData),
                Stream streamData => streamData,
                _ => throw new UnreachableException(),
            };
        }

        var worldData = await WorldData.LoadFromZipAsync(stream, Logger, cancellationToken);
        await stream.DisposeAsync();

        if (worldData is null)
        {
            return null;
        }

        var preview = await GeneratePreviewAsync(worldData, cancellationToken);

        if (preview is null)
        {
            return null;
        }

        return await StoreTemplate(templateId, name, preview, worldData, overwrite, type, cancellationToken);
    }

    public async Task<EncounterBuildplateEF?> ImportAdventureBuildplateAsync(Guid adventureId, string name, AdventureRarity rarity, AdventureEncounterType encounterType, string mapIcon, int weight, int blocksPerMeter, AdventureRarity chestRarity, Stream stream, bool fixUpBuildplate = false, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        if (fixUpBuildplate)
        {
            if (EventBusClient is null)
            {
                throw new InvalidOperationException($"Cannot fix up buildplate when {nameof(EventBusClient)} has not been provided.");
            }

            await using var sender = await EventBusClient.AddRequestSenderAsync();

            var fixedUpData = await sender.RequestAsync("buildplate-update", "updateBuildplate", stream, cancellationToken);

            if (fixedUpData is null)
            {
                LogBuildplateUpdaterNoResponse();
                return null;
            }

            stream = fixedUpData.Value.Value switch
            {
                string stringData => new MemoryStream(Base64.DecodeFromChars(stringData)),
                ReadOnlyMemory<byte> byteData => new ReadOnlyMemoryStream(byteData),
                Stream streamData => streamData,
                _ => throw new UnreachableException(),
            };
        }

        var worldData = await WorldData.LoadFromZipAsync(stream, Logger, cancellationToken);
        await stream.DisposeAsync();

        if (worldData is null)
        {
            return null;
        }

        EncounterBuildplateEF? existing;
        try
        {
            existing = await EarthDb.EncounterBuildplates
                .AsTracking()
                .FirstOrDefaultAsync(encounter => encounter.Id == adventureId, cancellationToken);
        }
        catch (Exception exception)
        {
            LogTemplateFetchError(exception, adventureId);
            return null;
        }

        if (existing is not null && !overwrite)
        {
            LogTemplateAlreadyExists(adventureId);
            return null;
        }

        if (existing is not null)
        {
            LogUpdatingTemplate(adventureId);
        }
        else
        {
            LogTemplateNotFoundDebug(adventureId);
        }

        var preview = await GeneratePreviewAsync(worldData, cancellationToken);

        Guid? serverDataObjectId;
        await using (var serverDataStream = new MemoryStream(worldData.ServerData))
        {
            serverDataObjectId = await ObjectStoreClient.StoreAsync(serverDataStream, cancellationToken);
        }

        if (serverDataObjectId is null)
        {
            LogTemplateServerDataStoreFail(adventureId);
            if (preview is not null)
            {
                await preview.DisposeAsync();
            }

            return null;
        }

        Guid? previewObjectId = null;
        if (preview is not null)
        {
            await using (preview)
            {
                previewObjectId = await ObjectStoreClient.StoreAsync(preview, cancellationToken);
            }
        }

        if (existing is not null)
        {
            var oldServerDataObjectId = existing.ServerDataObjectId;
            var oldPreviewObjectId = existing.PreviewObjectId;

            existing.Name = worldData.Name ?? name;
            existing.Rarity = worldData.Adventure?.Rarity ?? rarity;
            existing.EncounterType = worldData.Adventure?.EncounterType ?? encounterType;
            existing.MapIcon = worldData.Adventure?.MapIcon ?? mapIcon;
            existing.Size = worldData.Size;
            existing.Offset = worldData.Offset;
            existing.BlocksPerMeter = worldData.Adventure?.BlocksPerMeter ?? blocksPerMeter;
            existing.Night = worldData.Night;
            existing.Weight = worldData.Adventure?.Weight ?? weight;
            existing.ChestRarity = worldData.Adventure?.ChestRarity ?? chestRarity;
            existing.AdventureLogicJson = worldData.AdventureLogicJson;
            existing.ServerDataObjectId = serverDataObjectId.Value;
            existing.PreviewObjectId = previewObjectId;

            try
            {
                await EarthDb.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                LogTemplateSaveFail(exception, adventureId);
                EarthDb.Entry(existing).State = EntityState.Detached;
                await ObjectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
                if (previewObjectId is not null)
                {
                    await ObjectStoreClient.DeleteAsync(previewObjectId.Value, cancellationToken);
                }

                return null;
            }

            if (!Guid.IsNullOrZero(oldServerDataObjectId) && oldServerDataObjectId != serverDataObjectId.Value)
            {
                LogDeletingServerDataObject(oldServerDataObjectId);
                await ObjectStoreClient.DeleteAsync(oldServerDataObjectId, cancellationToken);
            }

            if (oldPreviewObjectId is { } oldPreview && !Guid.IsNullOrZero(oldPreview) && oldPreview != previewObjectId)
            {
                LogDeletingPreviewObject(oldPreview);
                await ObjectStoreClient.DeleteAsync(oldPreview, cancellationToken);
            }

            return existing;
        }

        var encounterBuildplate = new EncounterBuildplateEF
        {
            Id = adventureId,
            Name = worldData.Name ?? name,
            Rarity = worldData.Adventure?.Rarity ?? rarity,
            EncounterType = worldData.Adventure?.EncounterType ?? encounterType,
            MapIcon = worldData.Adventure?.MapIcon ?? mapIcon,
            Size = worldData.Size,
            Offset = worldData.Offset,
            BlocksPerMeter = worldData.Adventure?.BlocksPerMeter ?? blocksPerMeter,
            Night = worldData.Night,
            Weight = worldData.Adventure?.Weight ?? weight,
            ChestRarity = worldData.Adventure?.ChestRarity ?? chestRarity,
            AdventureLogicJson = worldData.AdventureLogicJson,
            ServerDataObjectId = serverDataObjectId.Value,
            PreviewObjectId = previewObjectId,
        };

        try
        {
            EarthDb.EncounterBuildplates.Add(encounterBuildplate);
            await EarthDb.SaveChangesAsync(cancellationToken);
            return encounterBuildplate;
        }
        catch (Exception exception)
        {
            LogTemplateSaveFail(exception, adventureId);
            await ObjectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
            if (previewObjectId is not null)
            {
                await ObjectStoreClient.DeleteAsync(previewObjectId.Value, cancellationToken);
            }

            return null;
        }
    }

    public async Task<Stream?> RegenerateTemplatePreviewAsync(Guid templateId, CancellationToken cancellationToken = default)
    {
        TemplateBuildplateEF? template;
        try
        {
            template = await EarthDb.TemplateBuildplates
                .AsTracking()
                .FirstOrDefaultAsync(template => template.Id == templateId, cancellationToken);
        }
        catch (Exception exception)
        {
            LogTemplateFetchError(exception, templateId);
            return null;
        }

        if (template is null)
        {
            LogTemplateNotFound(templateId);
            return null;
        }

        if (Guid.IsNullOrZero(template.ServerDataObjectId))
        {
            LogTemplateNoAssociatedServerData(templateId);
            return null;
        }

        using var serverData = await ObjectStoreClient.GetStreamAsync(template.ServerDataObjectId, cancellationToken);

        if (serverData is null)
        {
            LogTemplateServerDataLoadError(templateId);
            return null;
        }

        var worldData = await WorldData.LoadFromZipAsync(serverData, Logger, cancellationToken);

        if (worldData is null)
        {
            return null;
        }

        worldData = worldData with { Size = template.Size, Offset = template.Offset, Night = template.Night, };

        var preview = await GeneratePreviewAsync(worldData, cancellationToken);

        if (preview is null)
        {
            return null;
        }

        var newPreviewObjectId = await ObjectStoreClient.StoreAsync(preview, cancellationToken);
        if (newPreviewObjectId is null)
        {
            LogTemplatePreviewStoreFail(templateId);
            return null;
        }

        var oldPreviewObjectId = template.PreviewObjectId;

        template.PreviewObjectId = newPreviewObjectId.Value;

        try
        {
            await EarthDb.SaveChangesAsync(cancellationToken);

            if (!Guid.IsNullOrZero(oldPreviewObjectId))
            {
                await ObjectStoreClient.DeleteAsync(oldPreviewObjectId, cancellationToken);
                LogDeletedOldTemplatePreview(templateId);
            }

            return preview;
        }
        catch (Exception exception)
        {
            LogTemplatePreviewSaveFail(exception, templateId);
            await ObjectStoreClient.DeleteAsync(newPreviewObjectId.Value, cancellationToken);
            return null;
        }
    }

    public async Task<bool> RemoveTemplateAsync(Guid templateId, bool removeFromPlayers, CancellationToken cancellationToken = default)
    {
        LogRemovingTemplate(templateId);

        TemplateBuildplateEF? template;
        try
        {
            template = await EarthDb.TemplateBuildplates
                .AsTracking()
                .FirstOrDefaultAsync(template => template.Id == templateId, cancellationToken);
        }
        catch (Exception exception)
        {
            LogTemplateFetchError(exception, templateId);
            return false;
        }

        if (template is null)
        {
            LogTemplateNotFound(templateId);
            return true;
        }

        if (removeFromPlayers)
        {
            List<PlayerBuildplateEF> instances;

            try
            {
                instances = await EarthDb.PlayerBuildplates
                    .AsNoTracking()
                    .Where(buildplate => buildplate.TemplateId == templateId)
                    .ToListAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                LogGetBuildplatesBasedOnTemplateError(exception, templateId);
                return false;
            }

            LogPlayerBuildplateToRemoveCount(instances.Count);

            foreach (var buildplate in instances)
            {
                await RemoveBuildplateFromPlayer(buildplate.Id, buildplate.ProfileId, cancellationToken);
            }
        }

        try
        {
            EarthDb.TemplateBuildplates.Remove(template);

            await EarthDb.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            LogRemoveTemplateFail(exception, templateId);
            return false;
        }

        if (!Guid.IsNullOrZero(template.ServerDataObjectId))
        {
            await ObjectStoreClient.DeleteAsync(template.ServerDataObjectId, cancellationToken);
        }

        if (!Guid.IsNullOrZero(template.PreviewObjectId))
        {
            await ObjectStoreClient.DeleteAsync(template.PreviewObjectId, cancellationToken);
        }

        if (removeFromPlayers)
        {
            LogRemovedTemplateFromPlayers(templateId);
        }
        else
        {
            LogRemovedTemplate(templateId);
        }

        return true;
    }

    public async Task<PlayerBuildplateEF?> AddBuidplateToPlayer(Guid templateId, Guid profileId, CancellationToken cancellationToken = default)
    {
        TemplateBuildplateEF? template;
        try
        {
            template = await EarthDb.TemplateBuildplates
                .AsNoTracking()
                .FirstOrDefaultAsync(template => template.Id == templateId, cancellationToken);
        }
        catch (Exception exception)
        {
            LogTemplateFetchError(exception, templateId);
            return null;
        }

        if (template is null)
        {
            LogTemplateNotFound(templateId);
            return null;
        }

        var serverData = await ObjectStoreClient.GetArrayAsync(template.ServerDataObjectId, cancellationToken);

        if (serverData is null)
        {
            LogTemplateServerDataLoadError(templateId);
            return null;
        }

        var preview = await ObjectStoreClient.GetStreamAsync(template.PreviewObjectId, cancellationToken);

        if (preview is null)
        {
            LogTemplatePreviewLoadError(LogLevel.Warning, templateId);
            preview = await GeneratePreviewAsync(new WorldData(serverData, template.Size, template.Offset, template.Night), cancellationToken);

            if (preview is null)
            {
                return null;
            }
        }

        var buidplateId = Guid.CreateVersion7();

        var buildplate = await StoreBuildplate(templateId, profileId, buidplateId, template, serverData, preview, cancellationToken);

        if (buildplate is null)
        {
            await preview.DisposeAsync();
            return null;
        }

        await preview.DisposeAsync();

        return buildplate;
    }

    public async Task<bool> RegeneratePlayerBuildplatePreviewAsync(Guid profileId, Guid buildplateId, CancellationToken cancellationToken = default)
    {
        PlayerBuildplateEF? buildplate;

        try
        {
            buildplate = await EarthDb.PlayerBuildplates
                .AsTracking()
                .FirstOrDefaultAsync(buildplate => buildplate.Id == buildplateId && buildplate.ProfileId == profileId, cancellationToken);
        }
        catch (Exception exception)
        {
            LogBuildplateFetchError(exception, profileId, buildplateId);
            return false;
        }

        if (buildplate is null)
        {
            LogBuildplateNotFound(profileId, buildplateId);
            return false;
        }

        if (Guid.IsNullOrZero(buildplate.ServerDataObjectId))
        {
            LogBuildplateNoAssociatedServerData(profileId, buildplateId);
            return false;
        }

        using var serverData = await ObjectStoreClient.GetStreamAsync(buildplate.ServerDataObjectId, cancellationToken);

        if (serverData is null)
        {
            LogBuildplateServerDataLoadError(profileId, buildplateId);
            return false;
        }

        var worldData = await WorldData.LoadFromZipAsync(serverData, Logger, cancellationToken);

        if (worldData is null)
        {
            return false;
        }

        worldData = worldData with { Size = buildplate.Size, Offset = buildplate.Offset, Night = buildplate.Night, };

        var preview = await GeneratePreviewAsync(worldData, cancellationToken);

        if (preview is null)
        {
            return false;
        }

        var newPreviewObjectId = await ObjectStoreClient.StoreAsync(preview, cancellationToken);
        if (newPreviewObjectId is null)
        {
            LogBuildplatePreviewStoreFail(profileId, buildplateId);
            return false;
        }

        var oldPreviewObjectId = buildplate.PreviewObjectId;

        buildplate.PreviewObjectId = newPreviewObjectId.Value;

        try
        {
            await EarthDb.SaveChangesAsync(cancellationToken);

            if (!Guid.IsNullOrZero(oldPreviewObjectId))
            {
                await ObjectStoreClient.DeleteAsync(oldPreviewObjectId, cancellationToken);
                LogDeletedOldBuildplatePreview(profileId, buildplateId);
            }

            return true;
        }
        catch (Exception exception)
        {
            LogBuildplatePreviewSaveFail(exception, profileId, buildplateId);
            await ObjectStoreClient.DeleteAsync(newPreviewObjectId.Value, cancellationToken);
            return false;
        }
    }

    public async Task<bool> RemoveBuildplateFromPlayer(Guid buildplateId, Guid profileId, CancellationToken cancellationToken = default)
    {
        LogRemovingBuildplate(profileId, buildplateId);

        try
        {
            var buildplate = await EarthDb.PlayerBuildplates
                .AsTracking()
                .FirstOrDefaultAsync(buildplate => buildplate.Id == buildplateId && buildplate.ProfileId == profileId, cancellationToken);

            if (buildplate is null)
            {
                LogBuildplateNotFound(profileId, buildplateId);
                return true;
            }

            EarthDb.PlayerBuildplates.Remove(buildplate);
            await EarthDb.SaveChangesAsync(cancellationToken);

            if (!Guid.IsNullOrZero(buildplate.ServerDataObjectId))
            {
                LogDeletingServerDataObject(buildplate.ServerDataObjectId);
                await ObjectStoreClient.DeleteAsync(buildplate.ServerDataObjectId, cancellationToken);
            }

            if (!Guid.IsNullOrZero(buildplate.PreviewObjectId))
            {
                LogDeletingPreviewObject(buildplate.PreviewObjectId);
                await ObjectStoreClient.DeleteAsync(buildplate.PreviewObjectId, cancellationToken);
            }

            return true;
        }
        catch (Exception exception) when (exception is DbUpdateException or DbUpdateConcurrencyException)
        {
            LogRemoveBuildplateFail(exception, profileId, buildplateId);
            return false;
        }
        catch (Exception exception)
        {
            LogRemoveBuildplateFail(exception, profileId, buildplateId);
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (OwnsEarthDb)
        {
            EarthDb.Dispose();
        }

        if (OwnsEventBusClient && EventBusClient is not null)
        {
            await EventBusClient.DisposeAsync();
        }

        if (OwnsObjectStoreClient)
        {
            await ObjectStoreClient.DisposeAsync();
        }
    }

    private async Task<Stream?> GeneratePreviewAsync(WorldData worldData, CancellationToken cancellationToken)
    {
        string? preview;
        if (EventBusClient is not null)
        {
            LogGeneratingPreview();
            await using var requestSender = await EventBusClient.AddRequestSenderAsync();
            preview = (await requestSender.RequestAsync("buildplates", "preview", JsonSerializer.Serialize(new PreviewRequest(Convert.ToBase64String(worldData.ServerData), worldData.Night)), cancellationToken))?.Value as string;

            if (preview is null)
            {
                LogGeneratePreviewFailNoResponse();
            }
        }
        else
        {
            LogGeneratePreviewSkippedNotConnected();
            preview = null;
        }

        return preview is not null ? new MemoryStream(Encoding.ASCII.GetBytes(preview)) : null;
    }

    private async Task<TemplateBuildplateEF?> StoreTemplate(Guid templateId, string name, Stream preview, WorldData worldData, bool overwrite, TemplateBuildplateTypeEF type, CancellationToken cancellationToken)
    {
        TemplateBuildplateEF? template;
        try
        {
            template = await EarthDb.TemplateBuildplates
                .AsTracking()
                .FirstOrDefaultAsync(template => template.Id == templateId, cancellationToken);
        }
        catch (Exception exception)
        {
            LogTemplateFetchError(exception, templateId);
            return null;
        }

        if (template is not null && !overwrite)
        {
            LogTemplateAlreadyExists(templateId);
            return null;
        }

        if (template is not null)
        {
            LogUpdatingTemplate(templateId);
        }
        else
        {
            LogTemplateNotFoundDebug(templateId);
        }

        LogStoringTemplateWorldData();
        Guid? serverDataObjectId;
        await using (var serverDataStream = new MemoryStream(worldData.ServerData))
        {
            serverDataObjectId = await ObjectStoreClient.StoreAsync(serverDataStream, cancellationToken);
        }

        if (serverDataObjectId is null)
        {
            LogTemplateServerDataStoreFail(templateId);
            return null;
        }

        LogStoringTemplatePreview();
        var previewObjectId = await ObjectStoreClient.StoreAsync(preview, cancellationToken);
        if (previewObjectId is null)
        {
            LogTemplatePreviewStoreFail(templateId);
            await ObjectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
            return null;
        }

        var scale = worldData.Size switch
        {
            8 => 14,
            16 => 33,
            32 => 64,
            _ => 33,
        };

        if (template is not null)
        {
            var oldServerDataObjectId = template.ServerDataObjectId;
            var oldPreviewObjectId = template.PreviewObjectId;

            template.Name = name;
            template.Type = type;
            template.Size = worldData.Size;
            template.Offset = worldData.Offset;
            template.BlocksPerMeter = scale;
            template.Night = worldData.Night;
            template.ServerDataObjectId = serverDataObjectId.Value;
            template.PreviewObjectId = previewObjectId.Value;

            try
            {
                await EarthDb.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                LogTemplateSaveFail(exception, templateId);
                EarthDb.Entry(template).State = EntityState.Detached;
                await ObjectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
                await ObjectStoreClient.DeleteAsync(previewObjectId.Value, cancellationToken);
                return null;
            }

            if (!Guid.IsNullOrZero(oldServerDataObjectId) && oldServerDataObjectId != serverDataObjectId.Value)
            {
                LogDeletingServerDataObject(oldServerDataObjectId);
                await ObjectStoreClient.DeleteAsync(oldServerDataObjectId, cancellationToken);
            }

            if (!Guid.IsNullOrZero(oldPreviewObjectId) && oldPreviewObjectId != previewObjectId.Value)
            {
                LogDeletingPreviewObject(oldPreviewObjectId);
                await ObjectStoreClient.DeleteAsync(oldPreviewObjectId, cancellationToken);
            }

            return template;
        }

        template = new TemplateBuildplateEF()
        {
            Id = templateId,
            Name = name,
            Type = type,
            Size = worldData.Size,
            Offset = worldData.Offset,
            BlocksPerMeter = scale,
            Night = worldData.Night,
            ServerDataObjectId = serverDataObjectId.Value,
            PreviewObjectId = previewObjectId.Value,
        };

        try
        {
            EarthDb.TemplateBuildplates.Add(template);
            await EarthDb.SaveChangesAsync(cancellationToken);

            return template;
        }
        catch (Exception exception)
        {
            LogTemplateSaveFail(exception, templateId);
            EarthDb.Entry(template).State = EntityState.Detached;
            await ObjectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
            await ObjectStoreClient.DeleteAsync(previewObjectId.Value, cancellationToken);
            return null;
        }
    }

    private async Task<PlayerBuildplateEF?> StoreBuildplate(Guid templateId, Guid profileId, Guid buildplateId, TemplateBuildplateEF template, byte[] serverData, Stream preview, CancellationToken cancellationToken)
    {
        LogStoringServerData();
        Guid? serverDataObjectId;
        using (var serverDataStream = new MemoryStream(serverData))
        {
            serverDataObjectId = await ObjectStoreClient.StoreAsync(serverDataStream, cancellationToken);
        }

        if (serverDataObjectId is null)
        {
            LogBuildplateServerDataStoreFail(profileId, buildplateId);
            return null;
        }

        LogStoringPreview();
        var previewObjectId = await ObjectStoreClient.StoreAsync(preview, cancellationToken);
        if (previewObjectId is null)
        {
            LogBuildplatePreviewStoreFail(profileId, buildplateId);
            await ObjectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
            return null;
        }

        try
        {
            var lastModified = TimeProvider.GetUtcNow();

            var buildplate = new PlayerBuildplateEF()
            {
                Id = buildplateId,
                ProfileId = profileId,
                TemplateId = templateId,
                Name = template.Name,
                Size = template.Size,
                Offset = template.Offset,
                BlocksPerMeter = template.BlocksPerMeter,
                Night = template.Night,
                LastModified = lastModified,
                ServerDataObjectId = serverDataObjectId.Value,
                PreviewObjectId = previewObjectId.Value,
            };

            EarthDb.PlayerBuildplates.Add(buildplate);

            await EarthDb.SaveChangesAsync(cancellationToken);

            return buildplate;
        }
        catch (Exception exception)
        {
            LogBuildplateSaveFail(exception, profileId, buildplateId);
            await ObjectStoreClient.DeleteAsync(serverDataObjectId.Value, cancellationToken);
            await ObjectStoreClient.DeleteAsync(previewObjectId.Value, cancellationToken);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Buildplate updater did not respond to event bus request.")]
    private partial void LogBuildplateUpdaterNoResponse();

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to fetch template '{TemplateId}' from db")]
    private partial void LogTemplateFetchError(Exception exception, Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to fetch buildplate '{BuildplateId}' for profile '{ProfileId}' from db")]
    private partial void LogBuildplateFetchError(Exception exception, Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Template '{TemplateId}' does not exist")]
    public partial void LogTemplateNotFound(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Buildplate '{BuildplateId}' for profile '{ProfileId}' does not exist")]
    public partial void LogBuildplateNotFound(Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to get world data for template '{TemplateId}'")]
    public partial void LogTemplateServerDataLoadError(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to get world data for buildplate '{BuildplateId}' for profile '{ProfileId}'")]
    public partial void LogBuildplateServerDataLoadError(Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to store world data for template '{TemplateId}'")]
    private partial void LogTemplateServerDataStoreFail(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to store world data for buildplate '{BuildplateId}' for profile '{ProfileId}'")]
    private partial void LogBuildplateServerDataStoreFail(Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to store preview for template '{TemplateId}'")]
    private partial void LogTemplatePreviewStoreFail(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to store preview for buildplate '{BuildplateId}' for profile '{ProfileId}'")]
    private partial void LogBuildplatePreviewStoreFail(Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Deleted old preview for template '{TemplateId}'")]
    private partial void LogDeletedOldTemplatePreview(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Deleted old preview for buildplate '{BuildplateId}' for profile '{ProfileId}'")]
    private partial void LogDeletedOldBuildplatePreview(Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save preview to db for template '{TemplateId}'")]
    private partial void LogTemplatePreviewSaveFail(Exception exception, Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save preview to db for buildplate '{BuildplateId}' for profile '{ProfileId}'")]
    private partial void LogBuildplatePreviewSaveFail(Exception exception, Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removing template '{TemplateId}'")]
    private partial void LogRemovingTemplate(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removing buildplate '{BuildplateId}' for profile '{ProfileId}'")]
    private partial void LogRemovingBuildplate(Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error getting buildplates based on template '{TemplateId}'")]
    private partial void LogGetBuildplatesBasedOnTemplateError(Exception exception, Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Found {PlayerBuildplateCount} player buildplates to remove")]
    private partial void LogPlayerBuildplateToRemoveCount(int PlayerBuildplateCount);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to remove template '{TemplateId}' from db")]
    private partial void LogRemoveTemplateFail(Exception exception, Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to remove buildplate '{BuildplateId}' for profile '{ProfileId}' from db")]
    private partial void LogRemoveBuildplateFail(Exception exception, Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Removed template '{TemplateId}'")]
    private partial void LogRemovedTemplate(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Removed template '{TemplateId}', and associated profile buildplates")]
    private partial void LogRemovedTemplateFromPlayers(Guid TemplateId);

    [LoggerMessage(Message = "Could not get preview for template '{TemplateId}'")]
    private partial void LogTemplatePreviewLoadError(LogLevel logLevel, Guid TemplateId);

    [LoggerMessage(Message = "Could not get preview for template '{BuildplateId}'")]
    private partial void LogBuildplatePreviewLoadError(LogLevel logLevel, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Generating preview")]
    private partial void LogGeneratingPreview();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not get preview for buildplate (preview generator did not respond to event bus request)")]
    private partial void LogGeneratePreviewFailNoResponse();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preview was not generated because event bus is not connected")]
    private partial void LogGeneratePreviewSkippedNotConnected();

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleting world data object '{ServerDataObjectId}'")]
    private partial void LogDeletingServerDataObject(Guid ServerDataObjectId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleting preview object '{PreviewObjectId}'")]
    private partial void LogDeletingPreviewObject(Guid PreviewObjectId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Template '{TemplateId}' already exists")]
    private partial void LogTemplateAlreadyExists(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Updating existing template '{TemplateId}'")]
    private partial void LogUpdatingTemplate(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Template '{TemplateId}' not found")]
    private partial void LogTemplateNotFoundDebug(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Storing template world data")]
    private partial void LogStoringTemplateWorldData();

    [LoggerMessage(Level = LogLevel.Information, Message = "Storing template preview")]
    private partial void LogStoringTemplatePreview();

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save template '{TemplateId}' to db")]
    private partial void LogTemplateSaveFail(Exception exception, Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save buildplate '{BuildplateId}' for profile '{ProfileId}' to db")]
    private partial void LogBuildplateSaveFail(Exception exception, Guid ProfileId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Storing world data")]
    private partial void LogStoringServerData();

    [LoggerMessage(Level = LogLevel.Information, Message = "Storing preview")]
    private partial void LogStoringPreview();

    [LoggerMessage(Level = LogLevel.Error, Message = "Template '{TemplateId}' has no associated world data")]
    private partial void LogTemplateNoAssociatedServerData(Guid TemplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "'{ProfileId}''s buildplate '{BuildplateId}' has no associated world data")]
    private partial void LogBuildplateNoAssociatedServerData(Guid ProfileId, Guid BuildplateId);
}