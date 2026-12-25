using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Solace.Buildplate.Model;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Global;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Adventures;
using Solace.WebPortal.Common.Features.Common;

namespace Solace.WebPortal.Features.Adventures;

[Handler]
[MapGet("")]
[MapGroup<AdventuresGroup>]
[Authorize(Policy = Permissions.ViewBuildplates)]
public static partial class GetAdventures
{
    public sealed record Query(
        string? SearchTerm = null,
        AdventureRarityDto? Rarity = null,
        int Page = 1,
        int PageSize = 12
    );

    private static async ValueTask<PagedSearchResult<List<AdventureTemplateDto>>> HandleAsync(
        Query query,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        var page = int.Max(1, query.Page);
        var pageSize = int.Clamp(query.PageSize, 1, 100);

        IQueryable<EncounterBuildplateEF> dbQuery = earthDb.EncounterBuildplates
            .AsNoTracking()
            .OrderBy(encounter => encounter.Rarity)
            .ThenBy(encounter => encounter.Name);

        var totalCount = await dbQuery.CountAsync(cancellationToken);

        if (query.Rarity is { } rarityFilter && Enum.IsDefined(rarityFilter))
        {
            var dbRarity = (AdventureRarity)rarityFilter;
            dbQuery = dbQuery.Where(encounter => encounter.Rarity == dbRarity);
        }

        if (!string.IsNullOrWhiteSpace(query.SearchTerm))
        {
            var search = $"%{query.SearchTerm.Trim()}%";
            dbQuery = dbQuery.Where(encounter =>
                EF.Functions.ILike(encounter.Name, search) ||
                EF.Functions.ILike(encounter.Id.ToString(), search));
        }

        var matchingCount = await dbQuery.CountAsync(cancellationToken);

        var items = await dbQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(adventure => new AdventureTemplateDto(
                adventure.Id,
                adventure.Name,
                (AdventureRarityDto)adventure.Rarity,
                (AdventureEncounterTypeDto)adventure.EncounterType,
                (AdventureRarityDto)adventure.ChestRarity,
                adventure.Weight,
                adventure.Size,
                adventure.Offset,
                adventure.BlocksPerMeter,
                adventure.Night,
                adventure.AdventureLogicJson != null && adventure.AdventureLogicJson != "",
                adventure.ServerDataObjectId,
                adventure.PreviewObjectId))
            .ToListAsync(cancellationToken);

        return new(items, totalCount, matchingCount);
    }
}
