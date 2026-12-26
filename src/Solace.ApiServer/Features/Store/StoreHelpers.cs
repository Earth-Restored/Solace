using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.BuildplateImporter;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.Db.Playfab.Models.Items;
using Solace.Db.Playfab;
using Solace.EventBus.Client;
using Solace.ObjectStore.Client;
using Solace.StaticData;
using System.Diagnostics;

namespace Solace.ApiServer.Features.Store;

internal static partial class StoreHelpers
{
    public static async Task<(int Purchased, int Earned)?> ProcessPurchaseAsync(
        EarthDbContext earthDb,
        PlayfabDbContext playfabDb,
        EventBusClient eventBus,
        ObjectStoreClient objectStore,
        TimeProvider timeProvider,
        ILogger logger,
        Guid accountId,
        Guid itemId,
        int expectedPurchasePrice,
        CancellationToken cancellationToken)
    {
        var itemToPurchase = await playfabDb.Items
            .AsNoTracking()
            .Include(item => item.Data)
            .Where(item => item.Id == itemId)
            .Select(item => new { item.Purchasable, item.StartDate, item.Data, })
            .FirstOrDefaultAsync(cancellationToken);

        if (itemToPurchase is null)
        {
            LogPurchaseUnknownItem(logger, accountId, itemId);
            return null;
        }

        if (!itemToPurchase.Purchasable || itemToPurchase.StartDate > timeProvider.GetUtcNow())
        {
            return null;
        }

        int? playfabPrice = itemToPurchase.Data switch
        {
            BuildplateDataEF data => data.Cost,
            InventoryItemDataEF data => data.Cost,
            _ => null,
        };

        if (playfabPrice is not { } actualPurchasePrice)
        {
            return null;
        }

        if (expectedPurchasePrice != actualPurchasePrice)
        {
            return null;
        }

        await using var importer = new Importer(earthDb, eventBus, objectStore, logger, timeProvider)
        {
            OwnsEarthDb = false,
            OwnsEventBusClient = false,
            OwnsObjectStoreClient = false,
        };

        Rubies? rubies = null;

        switch (itemToPurchase.Data)
        {
            case BuildplateDataEF data:
                {
                    await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

                    try
                    {
                        var profile = await earthDb.Profiles
                            .AsTracking()
                            .FirstAsync(profile => profile.Id == accountId, cancellationToken: cancellationToken);

                        if (profile.Rubies.Total < expectedPurchasePrice)
                        {
                            LogPurchaseInsufficientRubies(logger, accountId, itemId);
                            break;
                        }

                        var buildplateId = await importer.AddBuidplateToPlayer(data.BuildplateId, accountId, cancellationToken);

                        if (buildplateId is null)
                        {
                            LogBuildplateAddFail(logger, accountId, data.BuildplateId);
                            break;
                        }

                        var spent = profile.Rubies.Spend(expectedPurchasePrice);
                        Debug.Assert(spent);

                        await earthDb.SaveChangesAsync(cancellationToken);
                        await transaction.CommitAsync(cancellationToken);

                        rubies = profile.Rubies;
                    }
                    catch (Exception exception)
                    {
                        LogPurchaseFailed(logger, exception, accountId, "Buildplate");
                        await transaction.RollbackAsync(cancellationToken);
                    }
                }

                break;
            case InventoryItemDataEF data:
                {
                    await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

                    try
                    {
                        var profile = await earthDb.Profiles
                            .AsTracking()
                            .FirstAsync(profile => profile.Id == accountId, cancellationToken: cancellationToken);

                        if (profile.Rubies.Total < expectedPurchasePrice)
                        {
                            LogPurchaseInsufficientRubies(logger, accountId, itemId);
                            break;
                        }

                        await InventoryUtils.AddStackableItemsAsync(earthDb, ResultsEF.Builder.Null, accountId, data.ItemId, data.Amount, cancellationToken);
                        await JournalUtils.AddCollectedItemAsync(earthDb, ResultsEF.Builder.Null, accountId, data.ItemId, timeProvider.GetUtcNow(), data.Amount, cancellationToken);

                        var spent = profile.Rubies.Spend(expectedPurchasePrice);
                        Debug.Assert(spent);

                        await earthDb.SaveChangesAsync(cancellationToken);
                        await transaction.CommitAsync(cancellationToken);

                        rubies = profile.Rubies;
                    }
                    catch (Exception exception)
                    {
                        LogPurchaseFailed(logger, exception, accountId, "Item");
                        await transaction.RollbackAsync(cancellationToken);
                    }
                }

                break;

            default:
                throw new UnreachableException($"Shop item '{itemId}' has unknown {nameof(Playfab.Item.ItemData)}");
        }

        if (rubies is null)
        {
            return null;
        }

        return (rubies.Purchased, rubies.Earned);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Player '{AccountId}' tried to purchase unknown item '{ItemId}' (playfab)")]
    private static partial void LogPurchaseUnknownItem(ILogger logger, Guid AccountId, Guid ItemId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Player {AccountId} tried to purchase item '{ItemId}' but does not have enough rubies")]
    private static partial void LogPurchaseInsufficientRubies(ILogger logger, Guid AccountId, Guid ItemId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to add buildplate {BuildplateId} to player {AccountId}")]
    private static partial void LogBuildplateAddFail(ILogger logger, Guid AccountId, Guid BuildplateId);

    [LoggerMessage(Level = LogLevel.Error, Message = "{PurchaseType} purchase failed for account '{AccountId}'")]
    private static partial void LogPurchaseFailed(ILogger logger, Exception exception, Guid AccountId, string PurchaseType);
}
