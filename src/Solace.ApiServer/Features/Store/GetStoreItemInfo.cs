using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Types.Store;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using System.Text;

namespace Solace.ApiServer.Features.Store;

[Handler]
[MapPost("commerce/storeItemInfo")]
[MapGroup<ApiV1Group>]
internal sealed partial class GetStoreItemInfo(
    EarthDbContext earthDb,
    ObjectStoreClient objectStore,
    ILogger<GetStoreItemInfo> logger)
{
    internal readonly record struct Command(HttpContext HttpContext);

    internal const int MaxBatchSize = 64;

    internal static StoreItemInfoRequest[] ClampRequest(StoreItemInfoRequest[] request)
        => request.Length > MaxBatchSize ? request[..MaxBatchSize] : request;

    private async ValueTask<EarthApiResponse<List<StoreItemInfo>>> HandleAsync(
        [AsParameters] Command command,
        CancellationToken cancellationToken)
    {
        var request = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.StoreItemInfoRequestArray, cancellationToken);

        if (request is null or { Length: 0 })
        {
            return new([]);
        }

        var clampedRequest = ClampRequest(request);

        List<StoreItemInfo> result = [with(clampedRequest.Length)];
        HashSet<(string StoreItemType, Guid Id)> seenItems = [];

        foreach (var item in clampedRequest)
        {
            switch (item.StoreItemType)
            {
                case "Buildplates":
                    {
                        if (!Guid.TryParse(item.Id, out var itemId) || !seenItems.Add((item.StoreItemType, itemId)))
                        {
                            break;
                        }

                        var buildplate = await earthDb.TemplateBuildplates
                            .AsNoTracking()
                            .Where(template => template.Id == itemId)
                            .Select(template => new { template.PreviewObjectId, template.Size, template.Offset, })
                            .FirstOrDefaultAsync(cancellationToken);

                        var storeItemType = Enum.Parse<StoreItemType>(item.StoreItemType);

                        if (buildplate is null)
                        {
                            LogBuildplateNotFound(logger, item.Id);
                            result.Add(new StoreItemInfo(itemId, storeItemType, StoreItemStatus.NotFound, item.StreamVersion, null, null, null, null, null));
                            break;
                        }

                        using var previewData = await objectStore.GetStreamAsync(buildplate.PreviewObjectId, cancellationToken);

                        if (previewData is null)
                        {
                            LogBuildplatePreviewGetError(logger, item.Id);
                            result.Add(new StoreItemInfo(itemId, storeItemType, StoreItemStatus.NotFound, item.StreamVersion, null, null, null, null, null));
                            break;
                        }

                        using var previewDataReader = new StreamReader(previewData, Encoding.ASCII);

                        var model = await previewDataReader.ReadToEndAsync(cancellationToken);

                        result.Add(new StoreItemInfo(
                            itemId,
                            storeItemType,
                            StoreItemStatus.Found,
                            item.StreamVersion,
                            model,
                            new Offset(0, buildplate.Offset, 0),
                            new Dimension(buildplate.Size, buildplate.Size),
                            null,
                            null));
                    }

                    break;
            }
        }

        return new(result);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Buildplate with id {BuildplateId} not found")]
    private static partial void LogBuildplateNotFound(ILogger logger, string BuildplateId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to get preview for buildplate {BuildplateId}")]
    private static partial void LogBuildplatePreviewGetError(ILogger logger, string BuildplateId);
}
