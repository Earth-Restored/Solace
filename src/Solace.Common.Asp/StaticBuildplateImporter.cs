using System.Buffers;
using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Solace.BuildplateImporter;
using Solace.Db.Earth;
using Solace.Db.Earth.Models;
using Solace.Db.Earth.Models.Global;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.Common.Asp;

public static partial class StaticBuildplateImporter
{
    public const string TemplateBuildplateEntityType = "TemplateBuildplate";
    public const string EncounterBuildplateEntityType = "EncounterBuildplate";

    public static async Task ImportStoreBuildplatesAsync(EarthDbContext earthDbContext, EventBusClient eventBus, ObjectStoreClient objectStore, StaticDataProvider staticData, bool fixUpBuildplates, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken = default)
    {
        await using var importer = new Importer(earthDbContext, eventBus, objectStore, logger, timeProvider)
        {
            OwnsEarthDb = false,
            OwnsEventBusClient = false,
            OwnsObjectStoreClient = false,
        };

        await ImportStoreBuildplatesAsync(
            earthDbContext,
            staticData,
            objectStore.ExistsAsync,
            (id, name, stream, overwrite, type, cancellationToken) => importer.ImportTemplateAsync(id, name, stream, fixUpBuildplates, overwrite, type, cancellationToken),
            logger,
            cancellationToken);
    }

    internal static async Task ImportStoreBuildplatesAsync(EarthDbContext earthDbContext, StaticDataProvider staticData, Func<Guid, CancellationToken, Task<bool>> objectExistsAsync, Func<Guid, string, Stream, bool, TemplateBuildplateTypeEF, CancellationToken, Task<TemplateBuildplateEF?>> importTemplateAsync, ILogger logger, CancellationToken cancellationToken = default)
    {
        LogImportingTemplates(logger, "store");

        var seededMap = await LoadSeededBuildplatesAsync(earthDbContext, cancellationToken);

        foreach (var staticBuildplate in staticData.Buildplates.StoreBuildplates)
        {
            var templateName = staticBuildplate.ReadMetadata()?.Name;
            if (string.IsNullOrWhiteSpace(templateName))
            {
                templateName = "unknown buildplate";
            }

            try
            {
                var entityKey = staticBuildplate.Id.ToString("D");
                var desiredHash = await ComputeBuildplateHashAsync(staticBuildplate, templateName, TemplateBuildplateTypeEF.Store, requiredLevel: null, order: null, cancellationToken);

                var existingBuildplate = await earthDbContext.TemplateBuildplates
                    .AsNoTracking()
                    .FirstOrDefaultAsync(buildplate => buildplate.Id == staticBuildplate.Id, cancellationToken);

                var isUpdate = existingBuildplate is not null;

                if (existingBuildplate is not null)
                {
                    seededMap.TryGetValue(entityKey, out var tracked);
                    var hashMatches = tracked is not null && string.Equals(tracked.ContentHash, desiredHash, StringComparison.Ordinal);
                    var objectsExist = await objectExistsAsync(existingBuildplate.ServerDataObjectId, cancellationToken)
                        && await objectExistsAsync(existingBuildplate.PreviewObjectId, cancellationToken);

                    if (hashMatches && objectsExist)
                    {
                        LogTemplateUpToDate(logger, "store", staticBuildplate.Id);
                        continue;
                    }

                    if (!hashMatches)
                    {
                        LogTemplateHashChanged(logger, "store", staticBuildplate.Id);
                    }
                    else
                    {
                        LogTemplateObjectsMissing(logger, "store", staticBuildplate.Id);
                    }
                }

                LogImportingTemplate(logger, "store", staticBuildplate.Id);

                TemplateBuildplateEF? template;
                await using (var buildplateData = staticBuildplate.OpenRead())
                {
                    template = await importTemplateAsync(staticBuildplate.Id, templateName, buildplateData, isUpdate, TemplateBuildplateTypeEF.Store, cancellationToken);
                }

                if (template is null)
                {
                    continue;
                }

                UpsertSeededEntity(earthDbContext, seededMap, TemplateBuildplateEntityType, entityKey, desiredHash);
                await earthDbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                LogFailedToImportTemplate(logger, exception, "store", staticBuildplate.Id);
            }
        }

        LogImportedTemplates(logger, "store");
    }

    public static async Task ImportLevelBuildplatesAsync(EarthDbContext earthDbContext, EventBusClient eventBus, ObjectStoreClient objectStore, StaticDataProvider staticData, bool fixUpBuildplates, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken = default)
    {
        await using var importer = new Importer(earthDbContext, eventBus, objectStore, logger, timeProvider)
        {
            OwnsEarthDb = false,
            OwnsEventBusClient = false,
            OwnsObjectStoreClient = false,
        };

        await ImportLevelBuildplatesAsync(
            earthDbContext,
            staticData,
            objectStore.ExistsAsync,
            (id, name, stream, overwrite, type, cancellationToken) => importer.ImportTemplateAsync(id, name, stream, fixUpBuildplates, overwrite, type, cancellationToken),
            logger,
            cancellationToken);
    }

    internal static async Task ImportLevelBuildplatesAsync(EarthDbContext earthDbContext, StaticDataProvider staticData, Func<Guid, CancellationToken, Task<bool>> objectExistsAsync, Func<Guid, string, Stream, bool, TemplateBuildplateTypeEF, CancellationToken, Task<TemplateBuildplateEF?>> importTemplateAsync, ILogger logger, CancellationToken cancellationToken = default)
    {
        LogImportingTemplates(logger, "level");

        var seededMap = await LoadSeededBuildplatesAsync(earthDbContext, cancellationToken);
        var order = 1000;

        foreach (var (staticBuildplate, buildplateInfo) in staticData.Buildplates.LevelBuildplates
            .Select(buildplate => (Buildplate: buildplate, Info: buildplate.GetInfo()))
            .OrderBy(item => item.Info.RequiredLevel ?? 1)
            .ThenBy(item => item.Buildplate.Id))
        {
            var buildplateOrder = order++;
            var templateName = buildplateInfo.Name;

            try
            {
                var entityKey = staticBuildplate.Id.ToString("D");
                var desiredHash = await ComputeBuildplateHashAsync(staticBuildplate, templateName, TemplateBuildplateTypeEF.LevelUp, buildplateInfo.RequiredLevel, buildplateOrder, cancellationToken);

                var existingBuildplate = await earthDbContext.TemplateBuildplates
                    .AsNoTracking()
                    .FirstOrDefaultAsync(buildplate => buildplate.Id == staticBuildplate.Id, cancellationToken);

                var isUpdate = existingBuildplate is not null;

                if (existingBuildplate is not null)
                {
                    seededMap.TryGetValue(entityKey, out var tracked);
                    var hashMatches = tracked is not null && string.Equals(tracked.ContentHash, desiredHash, StringComparison.Ordinal);
                    var objectsExist = await objectExistsAsync(existingBuildplate.ServerDataObjectId, cancellationToken)
                        && await objectExistsAsync(existingBuildplate.PreviewObjectId, cancellationToken);

                    if (hashMatches && objectsExist)
                    {
                        LogTemplateUpToDate(logger, "level", staticBuildplate.Id);
                        continue;
                    }

                    if (!hashMatches)
                    {
                        LogTemplateHashChanged(logger, "level", staticBuildplate.Id);
                    }
                    else
                    {
                        LogTemplateObjectsMissing(logger, "level", staticBuildplate.Id);
                    }
                }

                LogImportingTemplate(logger, "level", staticBuildplate.Id);

                TemplateBuildplateEF? template;
                await using (var buildplateData = staticBuildplate.OpenRead())
                {
                    template = await importTemplateAsync(staticBuildplate.Id, templateName, buildplateData, isUpdate, TemplateBuildplateTypeEF.LevelUp, cancellationToken);
                }

                if (template is null)
                {
                    continue;
                }

                template.RequiredLevel = buildplateInfo.RequiredLevel;
                template.Order = buildplateOrder;

                UpsertSeededEntity(earthDbContext, seededMap, TemplateBuildplateEntityType, entityKey, desiredHash);
                await earthDbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                LogFailedToImportTemplate(logger, exception, "level", staticBuildplate.Id);
            }
        }

        LogImportedTemplates(logger, "level");
    }

    public static async Task ImportAdventureBuildplatesAsync(EarthDbContext earthDbContext, EventBusClient eventBus, ObjectStoreClient objectStore, StaticDataProvider staticData, bool fixUpBuildplates, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken = default)
    {
        await using var importer = new Importer(earthDbContext, eventBus, objectStore, logger, timeProvider)
        {
            OwnsEarthDb = false,
            OwnsEventBusClient = false,
            OwnsObjectStoreClient = false,
        };

        await ImportAdventureBuildplatesAsync(
            earthDbContext,
            staticData,
            objectStore.ExistsAsync,
            (adventure, stream, overwrite, cancellationToken) => importer.ImportAdventureBuildplateAsync(
                adventure.Id,
                adventure.Name,
                adventure.Rarity,
                adventure.EncounterType,
                adventure.MapIcon,
                adventure.Weight,
                adventure.BlocksPerMeter,
                adventure.ChestRarity,
                stream,
                fixUpBuildplates,
                overwrite,
                cancellationToken),
            logger,
            cancellationToken);
    }

    internal static async Task ImportAdventureBuildplatesAsync(EarthDbContext earthDbContext, StaticDataProvider staticData, Func<Guid, CancellationToken, Task<bool>> objectExistsAsync, Func<StaticAdventures.StaticAdventure, Stream, bool, CancellationToken, Task<EncounterBuildplateEF?>> importAdventureAsync, ILogger logger, CancellationToken cancellationToken = default)
    {
        LogImportingTemplates(logger, "adventure");

        var seededMap = await LoadSeededEntitiesAsync(earthDbContext, EncounterBuildplateEntityType, cancellationToken);

        foreach (var staticAdventure in staticData.StaticAdventures.Adventures)
        {
            try
            {
                var entityKey = staticAdventure.Id.ToString("D");
                var desiredHash = await ComputeAdventureHashAsync(staticAdventure, cancellationToken);

                var existing = await earthDbContext.EncounterBuildplates
                    .AsNoTracking()
                    .FirstOrDefaultAsync(buildplate => buildplate.Id == staticAdventure.Id, cancellationToken);

                var isUpdate = existing is not null;

                if (existing is not null)
                {
                    seededMap.TryGetValue(entityKey, out var tracked);
                    var hashMatches = tracked is not null && string.Equals(tracked.ContentHash, desiredHash, StringComparison.Ordinal);
                    var objectsExist = await objectExistsAsync(existing.ServerDataObjectId, cancellationToken)
                        && (existing.PreviewObjectId is null || await objectExistsAsync(existing.PreviewObjectId.Value, cancellationToken));

                    if (hashMatches && objectsExist)
                    {
                        LogTemplateUpToDate(logger, "adventure", staticAdventure.Id);
                        continue;
                    }

                    if (!hashMatches)
                    {
                        LogTemplateHashChanged(logger, "adventure", staticAdventure.Id);
                    }
                    else
                    {
                        LogTemplateObjectsMissing(logger, "adventure", staticAdventure.Id);
                    }
                }

                LogImportingTemplate(logger, "adventure", staticAdventure.Id);

                EncounterBuildplateEF? imported;
                await using (var adventureData = staticAdventure.OpenRead())
                {
                    imported = await importAdventureAsync(staticAdventure, adventureData, isUpdate, cancellationToken);
                }

                if (imported is null)
                {
                    continue;
                }

                UpsertSeededEntity(earthDbContext, seededMap, EncounterBuildplateEntityType, entityKey, desiredHash);
                await earthDbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                LogFailedToImportTemplate(logger, exception, "adventure", staticAdventure.Id);
            }
        }

        LogImportedTemplates(logger, "adventure");
    }

    internal static async Task<string> ComputeAdventureHashAsync(StaticAdventures.StaticAdventure staticAdventure, CancellationToken cancellationToken = default)
    {
        var hash = new XxHash3();

        WriteString(hash, staticAdventure.Name);
        WriteInt(hash, (int)staticAdventure.Rarity);
        WriteInt(hash, (int)staticAdventure.EncounterType);
        WriteString(hash, staticAdventure.MapIcon);
        WriteInt(hash, staticAdventure.Weight);
        WriteInt(hash, staticAdventure.BlocksPerMeter);
        WriteInt(hash, (int)staticAdventure.ChestRarity);
        WriteInt(hash, staticAdventure.Night ? 1 : 0);

        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            await using var stream = staticAdventure.OpenRead();
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                hash.Append(buffer.AsSpan(0, bytesRead));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        Span<byte> hashBytes = stackalloc byte[8];
        hash.GetHashAndReset(hashBytes);
        return Convert.ToHexStringLower(hashBytes);
    }

    internal static async Task<string> ComputeBuildplateHashAsync(StaticBuidplate staticBuildplate, string templateName, TemplateBuildplateTypeEF type, int? requiredLevel, int? order, CancellationToken cancellationToken = default)
    {
        var hash = new XxHash3();

        WriteString(hash, templateName);
        WriteInt(hash, (int)type);
        WriteNullableInt(hash, requiredLevel);
        WriteNullableInt(hash, order);

        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            await using var stream = staticBuildplate.OpenRead();
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                hash.Append(buffer.AsSpan(0, bytesRead));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        Span<byte> hashBytes = stackalloc byte[8];
        hash.GetHashAndReset(hashBytes);
        return Convert.ToHexStringLower(hashBytes);
    }

    private static async Task<Dictionary<string, SeededEntity>> LoadSeededBuildplatesAsync(EarthDbContext earthDbContext, CancellationToken cancellationToken)
        => await LoadSeededEntitiesAsync(earthDbContext, TemplateBuildplateEntityType, cancellationToken);

    private static async Task<Dictionary<string, SeededEntity>> LoadSeededEntitiesAsync(EarthDbContext earthDbContext, string entityType, CancellationToken cancellationToken)
    {
        var seededRows = await earthDbContext.SeededEntities
            .AsTracking()
            .Where(entity => entity.EntityType == entityType)
            .ToListAsync(cancellationToken);

        return seededRows.ToDictionary(row => row.EntityKey, StringComparer.Ordinal);
    }

    private static void UpsertSeededEntity(EarthDbContext earthDbContext, Dictionary<string, SeededEntity> seededMap, string entityType, string entityKey, string contentHash)
    {
        if (seededMap.TryGetValue(entityKey, out var existing))
        {
            existing.ContentHash = contentHash;
            return;
        }

        var entry = new SeededEntity
        {
            EntityType = entityType,
            EntityKey = entityKey,
            ContentHash = contentHash,
        };

        earthDbContext.SeededEntities.Add(entry);
        seededMap[entityKey] = entry;
    }

    private static void WriteInt(XxHash3 hash, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        hash.Append(buffer);
    }

    private static void WriteNullableInt(XxHash3 hash, int? value)
    {
        ReadOnlySpan<byte> hasValue = [value.HasValue ? (byte)1 : (byte)0];
        hash.Append(hasValue);
        if (value.HasValue)
        {
            WriteInt(hash, value.Value);
        }
    }

    private static void WriteString(XxHash3 hash, string value)
    {
        var maxByteCount = Encoding.UTF8.GetMaxByteCount(value.Length);
        if (maxByteCount <= 256)
        {
            Span<byte> buffer = stackalloc byte[256];
            var written = Encoding.UTF8.GetBytes(value, buffer);
            WriteInt(hash, written);
            hash.Append(buffer[..written]);
            return;
        }

        var rented = ArrayPool<byte>.Shared.Rent(maxByteCount);
        try
        {
            var written = Encoding.UTF8.GetBytes(value, rented);
            WriteInt(hash, written);
            hash.Append(rented.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Importing {TemplateType} buildplates")]
    private static partial void LogImportingTemplates(ILogger logger, string TemplateType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{TemplateType} buildplate {BuildplateId} is up to date")]
    private static partial void LogTemplateUpToDate(ILogger logger, string TemplateType, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{TemplateType} buildplate {BuildplateId} content hash changed, re-importing")]
    private static partial void LogTemplateHashChanged(ILogger logger, string TemplateType, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{TemplateType} buildplate {BuildplateId} is missing object store data, re-importing")]
    private static partial void LogTemplateObjectsMissing(ILogger logger, string TemplateType, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Importing {TemplateType} buildplate {BuildplateId}")]
    private static partial void LogImportingTemplate(ILogger logger, string TemplateType, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to import {TemplateType} buildplate {BuildplateId}")]
    private static partial void LogFailedToImportTemplate(ILogger logger, Exception exception, string TemplateType, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Imported {TemplateType} buildplates")]
    private static partial void LogImportedTemplates(ILogger logger, string TemplateType);
}
