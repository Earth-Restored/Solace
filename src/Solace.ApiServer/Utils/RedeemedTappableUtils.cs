using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;

namespace Solace.ApiServer.Utils;

internal static class RedeemedTappableUtils
{
    public static async Task PruneAsync(EarthDbContext earthDb, DateTimeOffset currentTime, CancellationToken cancellationToken = default)
        => await earthDb.RedeemedTappables
            .Where(redeemedTappable => redeemedTappable.ExpiresAt < currentTime)
            .ExecuteDeleteAsync(cancellationToken);
}
