using Solace.AuthServer.Utils;
using Solace.Db;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.AuthServer;

public sealed class ChallengesDataSeeder(IServiceProvider serviceProvider) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var earthDb = scope.ServiceProvider.GetRequiredService<EarthDbContext>();
        await earthDb.Database.MigrateAsyncWithLock(cancellationToken);

        var staticData = scope.ServiceProvider.GetRequiredService<StaticDataProvider>();
        var timeProvider = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        await DataSeedUtils.SeedChallengesDataAsync(earthDb, staticData.Challenges, staticData.Catalog, update: false, force: false, timeProvider, cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
    }
}
