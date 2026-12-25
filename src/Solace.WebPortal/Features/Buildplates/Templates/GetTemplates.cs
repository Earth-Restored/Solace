using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Solace.Buildplate.Model;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Global;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Adventures;
using Solace.WebPortal.Common.Features.Buildplates;
using Solace.WebPortal.Common.Features.Common;

namespace Solace.WebPortal.Features.Buildplates.Templates;

[Handler]
[MapGet("")]
[MapGroup<TemplatesGroup>]
[Authorize(Policy = Permissions.ViewBuildplates)]
public static partial class GetTemplates
{
    public sealed record Query(
        string? SearchTerm = null,
        BuildplateTemplateTypeDto? Type = null,
        AdventureRarityDto? Rarity = null,
        bool IncludeAdventures = false,
        int Page = 1,
        int PageSize = 12
    );

    private static async ValueTask<PagedSearchResult<List<BuildplateTemplateDto>>> HandleAsync(
        Query query,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        var page = int.Max(1, query.Page);
        var pageSize = int.Clamp(query.PageSize, 1, 100);
        var includeAdventures = query.IncludeAdventures || query.Type == BuildplateTemplateTypeDto.Adventure;
        var search = !string.IsNullOrWhiteSpace(query.SearchTerm) ? $"%{query.SearchTerm.Trim()}%" : null;

        var totalCount = await earthDb.TemplateBuildplates.CountAsync(cancellationToken);
        if (includeAdventures)
        {
            totalCount += await earthDb.EncounterBuildplates.CountAsync(cancellationToken);
        }

        if (query.Type == BuildplateTemplateTypeDto.Adventure
            || (includeAdventures && query.Type is null && query.Rarity is not null))
        {
            var adventureQuery = BuildAdventureQuery(earthDb, search, query.Rarity);
            var matchingCount = await adventureQuery.CountAsync(cancellationToken);

            var items = await adventureQuery
                .OrderBy(adventure => adventure.Rarity)
                .ThenBy(adventure => adventure.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(adventure => new BuildplateTemplateDto(
                    adventure.Id,
                    adventure.Name,
                    BuildplateTemplateTypeDto.Adventure,
                    adventure.BlocksPerMeter,
                    adventure.Size,
                    adventure.Offset,
                    adventure.Night,
                    adventure.ServerDataObjectId,
                    adventure.PreviewObjectId,
                    new BuildplateTemplateAdventureInfoDto(
                        (AdventureRarityDto)adventure.Rarity,
                        (AdventureEncounterTypeDto)adventure.EncounterType,
                        (AdventureRarityDto)adventure.ChestRarity,
                        adventure.Weight,
                        adventure.AdventureLogicJson != null && adventure.AdventureLogicJson != "")))
                .ToListAsync(cancellationToken);

            return new(items, totalCount, matchingCount);
        }

        if (query.Type is { } templateType && Enum.IsDefined(templateType))
        {
            var dbType = (TemplateBuildplateTypeEF)templateType;
            var templateQuery = BuildTemplateQuery(earthDb, search, dbType);
            var matchingCount = await templateQuery.CountAsync(cancellationToken);

            var items = await templateQuery
                .OrderBy(template => template.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(template => new BuildplateTemplateDto(
                    template.Id,
                    template.Name,
                    (BuildplateTemplateTypeDto)template.Type,
                    template.BlocksPerMeter,
                    template.Size,
                    template.Offset,
                    template.Night,
                    template.ServerDataObjectId,
                    template.PreviewObjectId))
                .ToListAsync(cancellationToken);

            return new(items, totalCount, matchingCount);
        }

        if (!includeAdventures)
        {
            var templateQuery = BuildTemplateQuery(earthDb, search, typeFilter: null);
            var matchingCount = await templateQuery.CountAsync(cancellationToken);

            var items = await templateQuery
                .OrderBy(template => template.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(template => new BuildplateTemplateDto(
                    template.Id,
                    template.Name,
                    (BuildplateTemplateTypeDto)template.Type,
                    template.BlocksPerMeter,
                    template.Size,
                    template.Offset,
                    template.Night,
                    template.ServerDataObjectId,
                    template.PreviewObjectId))
                .ToListAsync(cancellationToken);

            return new(items, totalCount, matchingCount);
        }

        var templates = await BuildTemplateQuery(earthDb, search, typeFilter: null)
            .Select(template => new BuildplateTemplateDto(
                template.Id,
                template.Name,
                (BuildplateTemplateTypeDto)template.Type,
                template.BlocksPerMeter,
                template.Size,
                template.Offset,
                template.Night,
                template.ServerDataObjectId,
                template.PreviewObjectId))
            .ToListAsync(cancellationToken);

        var adventures = await BuildAdventureQuery(earthDb, search, rarityFilter: null)
            .Select(adventure => new BuildplateTemplateDto(
                adventure.Id,
                adventure.Name,
                BuildplateTemplateTypeDto.Adventure,
                adventure.BlocksPerMeter,
                adventure.Size,
                adventure.Offset,
                adventure.Night,
                adventure.ServerDataObjectId,
                adventure.PreviewObjectId,
                new BuildplateTemplateAdventureInfoDto(
                    (AdventureRarityDto)adventure.Rarity,
                    (AdventureEncounterTypeDto)adventure.EncounterType,
                    (AdventureRarityDto)adventure.ChestRarity,
                    adventure.Weight,
                    adventure.AdventureLogicJson != null && adventure.AdventureLogicJson != "")))
            .ToListAsync(cancellationToken);

        var combined = templates
            .Concat(adventures)
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Id)
            .ToList();

        var pagedItems = combined
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return new(pagedItems, totalCount, combined.Count);
    }

    private static IQueryable<TemplateBuildplateEF> BuildTemplateQuery(EarthDbContext earthDb, string? search, TemplateBuildplateTypeEF? typeFilter)
    {
        var dbQuery = earthDb.TemplateBuildplates.AsNoTracking();

        if (typeFilter is { } type)
        {
            dbQuery = dbQuery.Where(buildplate => buildplate.Type == type);
        }

        if (search is not null)
        {
            dbQuery = dbQuery.Where(buildplate =>
                EF.Functions.ILike(buildplate.Name, search) ||
                EF.Functions.ILike(buildplate.Id.ToString(), search));
        }

        return dbQuery;
    }

    private static IQueryable<EncounterBuildplateEF> BuildAdventureQuery(EarthDbContext earthDb, string? search, AdventureRarityDto? rarityFilter)
    {
        var dbQuery = earthDb.EncounterBuildplates.AsNoTracking();

        if (rarityFilter is { } rarity && Enum.IsDefined(rarity))
        {
            var dbRarity = (AdventureRarity)rarity;
            dbQuery = dbQuery.Where(encounter => encounter.Rarity == dbRarity);
        }

        if (search is not null)
        {
            dbQuery = dbQuery.Where(encounter =>
                EF.Functions.ILike(encounter.Name, search) ||
                EF.Functions.ILike(encounter.Id.ToString(), search));
        }

        return dbQuery;
    }
}
