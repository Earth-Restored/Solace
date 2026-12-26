using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Services;

internal sealed partial class RedeemedTappablePrunerService(
    IDbContextFactory<EarthDbContext> earthDbFactory,
    TimeProvider timeProvider,
    ILogger<RedeemedTappablePrunerService> logger) : BackgroundService
{
    private static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PruneInterval, timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var earthDb = await earthDbFactory.CreateDbContextAsync(stoppingToken);
                await RedeemedTappableUtils.PruneAsync(earthDb, timeProvider.GetUtcNow(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogPruneRedeemedTappablesFailed(exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to prune expired redeemed tappables")]
    private partial void LogPruneRedeemedTappablesFailed(Exception exception);
}
