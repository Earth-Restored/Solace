using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Player;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Players;

namespace Solace.WebPortal.Features.Players;

[Handler]
[MapPost("{profileId}/tutorial")]
[MapGroup<PlayersGroup>]
[Authorize]
public static partial class UpdatePlayerTutorial
{
    public sealed record Command([property: FromRoute] Guid ProfileId, [property: FromBody] UpdatePlayerTutorialCommand Body);

    private static async ValueTask<Results<Ok, BadRequest<string>, NotFound, UnauthorizedHttpResult, ForbidHttpResult>> HandleAsync(
        Command command,
        EarthDbContext earthDb,
        IHttpContextAccessor httpContextAccessor,
        CancellationToken cancellationToken)
    {
        var httpUser = httpContextAccessor.HttpContext?.User;
        if (httpUser is null)
        {
            return TypedResults.Unauthorized();
        }

        var profile = await earthDb.Profiles
            .AsTracking()
            .FirstOrDefaultAsync(profile => profile.Id == command.ProfileId, cancellationToken);

        if (profile is null)
        {
            return TypedResults.NotFound();
        }

        var canManagePlayers = httpUser.HasPermission(Permissions.ManagePlayers);
        var userId = httpUser.GetIdLong();
        var ownsProfile = profile.WebPortalAccountId == userId;

        switch (command.Body.Action)
        {
            case TutorialAction.Complete:
                if (!canManagePlayers && !ownsProfile)
                {
                    return TypedResults.Forbid();
                }

                await earthDb.Tokens
                    .OfType<TutorialTokenEF>()
                    .Where(token => token.ProfileId == profile.Id)
                    .ExecuteDeleteAsync(cancellationToken);

                profile.TutorialSeeded = true;
                profile.TutorialCompleted = true;
                break;

            case TutorialAction.Reset:
                if (!canManagePlayers)
                {
                    return TypedResults.Forbid();
                }

                await earthDb.Tokens
                    .OfType<TutorialTokenEF>()
                    .Where(token => token.ProfileId == profile.Id)
                    .ExecuteDeleteAsync(cancellationToken);

                profile.TutorialSeeded = true;
                profile.TutorialCompleted = false;
                earthDb.Tokens.AddRange(TutorialTokenSeeder.CreateMilestoneATokens(profile.Id));
                break;

            default:
                return TypedResults.BadRequest("Invalid tutorial action.");
        }

        await earthDb.SaveChangesAsync(cancellationToken);

        await earthDb.ProfileVersions
            .Where(versions => versions.Id == profile.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(versions => versions.Tokens, versions => versions.Tokens + 1)
                .SetProperty(versions => versions.Challenges, versions => versions.Challenges + 1), cancellationToken);

        return TypedResults.Ok();
    }
}
