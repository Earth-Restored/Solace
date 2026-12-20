using Solace.AuthServer.Utils;
using Solace.Db;
using Solace.Db.Earth;
using Solace.EventBus.Client;
using Solace.StaticData;

namespace Solace.AuthServer;

public sealed partial class ChallengesDataSeeder(IServiceProvider serviceProvider, ILogger<ChallengesDataSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var earthDb = scope.ServiceProvider.GetRequiredService<EarthDbContext>();
        await earthDb.Database.MigrateAsyncWithLock(cancellationToken);

        var staticData = scope.ServiceProvider.GetRequiredService<StaticDataProvider>();
        var timeProvider = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var result = await DataSeedUtils.SeedChallengesDataAsync(earthDb, staticData.Challenges, staticData.Catalog, update: true, force: false, timeProvider, cancellationToken);
        if (result.Changed || result.SkippedModified > 0 || result.SkippedDeleted > 0)
        {
            LogChallengesDataSynced(staticData.Challenges.Version, result.Inserted, result.Updated, result.Removed, result.SkippedModified, result.SkippedDeleted);
        }

        if (result.Changed)
        {
            var eventBus = scope.ServiceProvider.GetRequiredService<EventBusClient>();
            await eventBus.PublishAsync("seasons", "seasons_data_updated", string.Empty, cancellationToken);
            await eventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
            await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Challenges data synced to v{Version} (inserted: {Inserted}, updated: {Updated}, removed: {Removed}, skipped modified: {SkippedModified}, skipped deleted: {SkippedDeleted}).")]
    private partial void LogChallengesDataSynced(Version version, int inserted, int updated, int removed, int skippedModified, int skippedDeleted);
}
