using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.ResourcePacks;
using Solace.EventBus.Client;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Seasons;
using Solace.WebPortal.Features.Catalog;

namespace Solace.WebPortal.Features.Seasons;

[Handler]
[MapPost("{seasonId:guid}/copy")]
[MapGroup<SeasonsGroup>]
[Authorize(Policy = Permissions.EditSeasonsAndChallenges)]
public static partial class CopySeason
{
    public sealed record Command([property: FromRoute] Guid SeasonId);

    private static async ValueTask<Results<Ok<SeasonPreviewDto>, NotFound>> HandleAsync(
        Command command,
        EarthDbContext earthDb,
        EventBusClient eventBus,
        GenoaResourcepackCacheService resourcepackCache,
        CancellationToken cancellationToken
    )
    {
        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var sourceSeason = await earthDb.Seasons
            .AsNoTracking()
            .Include(season => season.Challenges)
            .FirstOrDefaultAsync(season => season.Id == command.SeasonId, cancellationToken);

        if (sourceSeason is null)
        {
            return TypedResults.NotFound();
        }

        var maxSeasonNumber = await earthDb.Seasons
            .AsNoTracking()
            .MaxAsync(season => (int?)season.SeasonNumber, cancellationToken) ?? 0;
        var nextSeasonNumber = maxSeasonNumber + 1;

        var challengeIdMap = sourceSeason.Challenges.ToDictionary(challenge => challenge.Id, _ => Guid.NewGuid());

        var copiedSeason = new SeasonEF
        {
            Id = Guid.NewGuid(),
            SeasonNumber = nextSeasonNumber,
            StartDate = null,
            EndDate = null,
            IsActive = false,
            Version = 1,
            ExclusiveRewards = sourceSeason.ExclusiveRewards?.DeepCopy(),
            Challenges = [],
        };

        foreach (var sourceChallenge in sourceSeason.Challenges)
        {
            copiedSeason.Challenges.Add(new ChallengeDefinitionEF
            {
                Id = challengeIdMap[sourceChallenge.Id],
                SeasonId = copiedSeason.Id,
                ParentId = sourceChallenge.ParentId is { } parentId && challengeIdMap.TryGetValue(parentId, out var mappedParentId)
                    ? mappedParentId
                    : null,
                PrerequisiteIds = [.. sourceChallenge.PrerequisiteIds
                    .Where(challengeIdMap.ContainsKey)
                    .Select(prereqId => challengeIdMap[prereqId])
                    .Distinct()],
                PrerequisiteLogicalCondition = sourceChallenge.PrerequisiteLogicalCondition,
                Order = sourceChallenge.Order,
                TotalThreshold = sourceChallenge.TotalThreshold,
                ObjectiveType = sourceChallenge.ObjectiveType,
                ObjectiveTarget = sourceChallenge.ObjectiveTarget,
                IsFinalSeasonChallenge = sourceChallenge.IsFinalSeasonChallenge,
                Rewards = sourceChallenge.Rewards.DeepCopy(),
            });
        }

        earthDb.Seasons.Add(copiedSeason);

        var sourceSeasonKey = $"season_{sourceSeason.SeasonNumber}";
        var targetSeasonKey = $"season_{nextSeasonNumber}";
        var keyMap = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"seasons.{sourceSeasonKey}.event_name"] = $"seasons.{targetSeasonKey}.event_name",
            [$"seasons.{sourceSeasonKey}.event_description"] = $"seasons.{targetSeasonKey}.event_description",
            [$"seasons.{sourceSeasonKey}.intro.body"] = $"seasons.{targetSeasonKey}.intro.body",
            [$"seasons.{sourceSeasonKey}.progress"] = $"seasons.{targetSeasonKey}.progress",
            [$"seasons.{sourceSeasonKey}.complete"] = $"seasons.{targetSeasonKey}.complete",
        };

        foreach (var (oldId, newId) in challengeIdMap)
        {
            keyMap[$"challenge_{oldId}.desc.single"] = $"challenge_{newId}.desc.single";
            keyMap[$"challenge_{oldId}.desc.multiple"] = $"challenge_{newId}.desc.multiple";
        }

        var sourceTranslationKeys = keyMap.Keys.ToHashSet(StringComparer.Ordinal);
        var targetTranslationKeys = keyMap.Values.ToHashSet(StringComparer.Ordinal);

        var existingTargetTranslations = await earthDb.ResourcePackTranslations
            .AsTracking()
            .Where(translation => targetTranslationKeys.Contains(translation.Key))
            .ToListAsync(cancellationToken);

        if (existingTargetTranslations.Count > 0)
        {
            earthDb.ResourcePackTranslations.RemoveRange(existingTargetTranslations);
        }

        var sourceTranslations = await earthDb.ResourcePackTranslations
            .AsNoTracking()
            .Where(translation => sourceTranslationKeys.Contains(translation.Key))
            .ToListAsync(cancellationToken);

        var sourceEventNameKey = $"seasons.{sourceSeasonKey}.event_name";
        foreach (var translation in sourceTranslations)
        {
            if (!keyMap.TryGetValue(translation.Key, out var targetKey))
            {
                continue;
            }

            var value = string.Equals(translation.Key, sourceEventNameKey, StringComparison.Ordinal)
                ? $"{translation.Value} (Copy)"
                : translation.Value;

            earthDb.ResourcePackTranslations.Add(new ResourcePackTranslationEF
            {
                Language = translation.Language,
                Key = targetKey,
                Value = value,
            });
        }

        var sourceAssetPrefix = $"textures/ui/seasons/{sourceSeasonKey}/";
        var targetAssetPrefix = $"textures/ui/seasons/{targetSeasonKey}/";

        var texturesToCopy = await resourcepackCache.GetResourcePackFilesByPrefixAsync(sourceAssetPrefix, cancellationToken);

#pragma warning disable HAM0004 // String operation does not use StringComparison.Ordinal by default
        var sourceAssets = await earthDb.ResourcePackAssets
            .AsNoTracking()
            .Where(asset => asset.Path.StartsWith(sourceAssetPrefix))
            .ToListAsync(cancellationToken);
#pragma warning restore HAM0004 // String operation does not use StringComparison.Ordinal by default

        foreach (var sourceAsset in sourceAssets)
        {
            var relativePath = sourceAsset.Path[sourceAssetPrefix.Length..];
            if (!string.IsNullOrEmpty(relativePath))
            {
                texturesToCopy[relativePath] = [.. sourceAsset.Data];
            }
        }

        if (texturesToCopy.Count > 0)
        {
#pragma warning disable HAM0004 // String operation does not use StringComparison.Ordinal by default
            var existingTargetAssets = await earthDb.ResourcePackAssets
                .AsTracking()
                .Where(asset => asset.Path.StartsWith(targetAssetPrefix))
                .ToDictionaryAsync(asset => asset.Path, StringComparer.Ordinal, cancellationToken);
#pragma warning restore HAM0004 // String operation does not use StringComparison.Ordinal by default

            foreach (var (relativePath, bytes) in texturesToCopy)
            {
                var targetPath = targetAssetPrefix + relativePath;
                if (existingTargetAssets.TryGetValue(targetPath, out var existingAsset))
                {
                    existingAsset.Data = bytes;
                }
                else
                {
                    earthDb.ResourcePackAssets.Add(new ResourcePackAssetEF
                    {
                        Path = targetPath,
                        Data = bytes,
                    });
                }
            }
        }

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await eventBus.PublishAsync("seasons", "seasons_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);

        var dto = await SeasonUtils.ToPreviewDtoAsync(earthDb, copiedSeason, cancellationToken);
        return TypedResults.Ok(dto);
    }
}
