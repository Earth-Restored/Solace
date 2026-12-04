using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Solace.AuthServer.Utils;
using Solace.Db.Earth;
using Solace.StaticData;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;

namespace Solace.WebPortal.Features.Challenges.Data;

[Handler]
[MapGet("data/version")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.ViewSeasonsAndChallenges)]
public static partial class GetVersion
{
    public sealed record Query;

    private static async ValueTask<ChallengesVersionInfo> HandleAsync(
        Query _,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        CancellationToken cancellationToken
    )
    {
        var seedHistory = await earthDb.SeedingHistory
            .AsNoTracking()
            .FirstOrDefaultAsync(history => history.Key == DataSeedUtils.ChallengesDataSeedKey, cancellationToken);

        return new ChallengesVersionInfo(
            seedHistory?.Version,
            staticData.Challenges.Version
        );
    }
}
