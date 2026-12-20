using Solace.AuthServer.Utils;
using Solace.Db;
using Solace.Db.Playfab;
using Solace.EventBus.Client;
using Solace.StaticData;

namespace Solace.AuthServer;

public sealed partial class PlayfabDataSeeder(IServiceProvider serviceProvider, ILogger<PlayfabDataSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var playfabDb = scope.ServiceProvider.GetRequiredService<PlayfabDbContext>();
        await playfabDb.Database.MigrateAsyncWithLock(cancellationToken);

        var staticData = scope.ServiceProvider.GetRequiredService<StaticDataProvider>();
        var timeProvider = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var result = await DataSeedUtils.SeedPlayfabDataAsync(playfabDb, staticData.Playfab, update: true, force: false, timeProvider, cancellationToken);
        if (result.Changed || result.SkippedModified > 0 || result.SkippedDeleted > 0)
        {
            LogPlayfabDataSynced(staticData.Playfab.Version, result.Inserted, result.Updated, result.Removed, result.SkippedModified, result.SkippedDeleted);
        }

        if (result.Changed)
        {
            var eventBus = scope.ServiceProvider.GetRequiredService<EventBusClient>();
            await eventBus.PublishAsync("playfab", "shop_data_updated", string.Empty, cancellationToken);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Playfab store data synced to v{Version} (inserted: {Inserted}, updated: {Updated}, removed: {Removed}, skipped modified: {SkippedModified}, skipped deleted: {SkippedDeleted}).")]
    private partial void LogPlayfabDataSynced(Version version, int inserted, int updated, int removed, int skippedModified, int skippedDeleted);
}
