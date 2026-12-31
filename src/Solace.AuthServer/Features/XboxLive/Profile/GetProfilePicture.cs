using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.XboxLive.Profile;

[Handler]
[MapGet("xboxlive/profile/picture/{ProfileId:guid}")]
public sealed partial class GetProfilePicture(
    IHttpContextAccessor httpContextAccessor,
    IWebHostEnvironment webHostEnvironment,
    EarthDbContext earthDb
)
{
    public sealed record Query
    {
        [FromRoute]
        public required Guid ProfileId { get; init; }

        [FromQuery(Name = "w")]
        public int? Width { get; init; }

        [FromQuery(Name = "h")]
        public int? Height { get; init; }

        [FromQuery(Name = "v")]
        public string? Version { get; init; }
    }

    private async ValueTask<Results<FileContentHttpResult, FileStreamHttpResult, NotFound>> HandleAsync(
        Query query,
        CancellationToken cancellationToken)
    {
        var profile = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == query.ProfileId)
            .Select(profile => new { profile.SkinImageData })
            .FirstOrDefaultAsync(cancellationToken);

        if (profile is null)
        {
            return TypedResults.NotFound();
        }

        var responseHeaders = httpContextAccessor.HttpContext?.Response.Headers;

        if (profile.SkinImageData is { Length: > 0 })
        {
            var width = query.Width ?? query.Height ?? SkinFaceRenderer.DefaultSize;
            var height = query.Height ?? query.Width ?? SkinFaceRenderer.DefaultSize;

            var facePng = SkinFaceRenderer.TryRenderFacePng(profile.SkinImageData, width, height);
            if (facePng is not null)
            {
                if (responseHeaders is not null)
                {
                    var currentVersion = ProfileUtils.ComputeSkinVersion(profile.SkinImageData);
                    responseHeaders[HeaderNames.CacheControl] = string.Equals(query.Version, currentVersion, StringComparison.Ordinal)
                        ? "public, max-age=31536000, immutable"
                        : "no-cache";
                }

                return TypedResults.File(facePng, "image/png");
            }
        }

        var defaultPicture = webHostEnvironment.WebRootFileProvider.GetFileInfo(ProfileUtils.DefaultPicturePath);
        if (!defaultPicture.Exists)
        {
            return TypedResults.NotFound();
        }

        responseHeaders?[HeaderNames.CacheControl] = "no-cache";

        return TypedResults.File(defaultPicture.CreateReadStream(), "image/png");
    }
}
