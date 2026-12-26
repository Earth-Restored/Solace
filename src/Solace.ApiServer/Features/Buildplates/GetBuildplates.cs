using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Utils;
using Solace.Common.Asp;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Solace.StaticData;
using System.Text;

namespace Solace.ApiServer.Features.Buildplates;

[Handler]
[MapGet("buildplates")]
[MapGroup<ApiV1Group>]
internal sealed partial class GetBuildplates(
    EarthDbContext earthDb,
    EventBusClient eventBus,
    ObjectStoreClient objectStore,
    StaticDataProvider staticData,
    TimeProvider timeProvider,
    ILogger<GetBuildplates> logger)
{
    internal readonly record struct Query(HttpContext HttpContext);

    private async ValueTask<Results<Ok<EarthApiResponse<List<OwnedBuildplate>>>, NotFound, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var currentProfileLevel = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == profileId)
            .Select(profile => (int?)profile.Level)
            .FirstOrDefaultAsync(cancellationToken);

        if (currentProfileLevel is null)
        {
            return TypedResults.NotFound();
        }

        await LevelBuildplateSeeder.SeedLevelBuildplates(profileId, earthDb, eventBus, objectStore, staticData.Buildplates, timeProvider, logger, cancellationToken);

        var buildplates = await earthDb.PlayerBuildplates
            .AsNoTracking()
            .Where(buildplate => buildplate.ProfileId == profileId)
            .Select(buildplate => new { buildplate.TemplateId, buildplate.PreviewObjectId, buildplate.Id, buildplate.Size, buildplate.Offset, buildplate.BlocksPerMeter, buildplate.LastModified, })
            .ToListAsync(cancellationToken);

        var templateIds = buildplates
            .Select(buildplate => buildplate.TemplateId)
            .WhereNotNull()
            .ToHashSet();

        var templates = await earthDb.TemplateBuildplates
            .AsNoTracking()
            .Where(template => templateIds.Contains(template.Id))
            .Select(template => new { template.Id, template.RequiredLevel, template.Order, })
            .ToDictionaryAsync(template => template.Id, cancellationToken);

        var buildplateTasks = buildplates.Select(async buildplate =>
        {
            using var previewData = await objectStore.GetStreamAsync(buildplate.PreviewObjectId, cancellationToken);
            if (previewData is null)
            {
                LogBuildplatePreviewNotFound(logger, buildplate.PreviewObjectId, buildplate.Id);
                return null;
            }

            if (buildplate.TemplateId is null || !templates.TryGetValue(buildplate.TemplateId.Value, out var template))
            {
                template = null;
            }

            using var previewDataReader = new StreamReader(previewData, Encoding.ASCII);

            var model = await previewDataReader.ReadToEndAsync(cancellationToken);
            return new OwnedBuildplate(
                buildplate.Id.ToString(),
                buildplate.TemplateId?.ToString() ?? "00000000-0000-0000-0000-000000000000",
                new Dimension(buildplate.Size, buildplate.Size),
                new Offset(0, buildplate.Offset, 0),
                buildplate.BlocksPerMeter,
                OwnedBuildplateType.SURVIVAL,
                SurfaceOrientation.HORIZONTAL,
                model,
                template?.Order ?? 0,
                currentProfileLevel < (template?.RequiredLevel ?? 1),
                template?.RequiredLevel ?? 1,
                false,
                TimeFormatter.FormatTime(buildplate.LastModified),
                0,
                ""
            );
        });

        var results = await Task.WhenAll(buildplateTasks);
        var ownedBuildplates = results.WhereNotNull().ToList();

        return TypedResults.Ok(new EarthApiResponse<List<OwnedBuildplate>>(ownedBuildplates));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview object {PreviewObjectId} for buildplate {BuildplateId} could not be loaded from object store")]
    private static partial void LogBuildplatePreviewNotFound(ILogger logger, Guid PreviewObjectId, Guid BuildplateId);
}
