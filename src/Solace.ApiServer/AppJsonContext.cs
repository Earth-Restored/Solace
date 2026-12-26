using System.Text.Json;
using System.Text.Json.Serialization;
using Solace.ApiServer.Features.Adventures;
using Solace.ApiServer.Features.Buildplates;
using Solace.ApiServer.Features.EnvironmentSettings;
using Solace.ApiServer.Features.Inventory;
using Solace.ApiServer.Features.Products;
using Solace.ApiServer.Features.ResourcePack;
using Solace.ApiServer.Features.Signin;
using Solace.ApiServer.Features.Store;
using Solace.ApiServer.Features.Tappables;
using Solace.ApiServer.Features.Tokens;
using Solace.ApiServer.Features.Workshop;
using Solace.ApiServer.Types.Boost;
using Solace.ApiServer.Types.Buildplates;
using Solace.ApiServer.Types.Catalog;
using Solace.ApiServer.Types.Challenges;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Types.Inventory;
using Solace.ApiServer.Types.Journal;
using Solace.ApiServer.Types.Profile;
using Solace.ApiServer.Types.Store;
using Solace.ApiServer.Types.Tappables;
using Solace.ApiServer.Types.Workshop;
using Solace.ApiServer.Utils;

namespace Solace.ApiServer;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(EarthApiResponse))]
[JsonSerializable(typeof(EarthApiResponse<TappablesResponse>))]
[JsonSerializable(typeof(EarthApiResponse<RedeemTappableResponse>))]
[JsonSerializable(typeof(EarthApiResponse<Dictionary<Guid, EncounterState>>))]
[JsonSerializable(typeof(EarthApiResponse<InventoryResponse>))]
[JsonSerializable(typeof(EarthApiResponse<ProfileResponse>))]
[JsonSerializable(typeof(EarthApiResponse<ChallengesResponse>))]
[JsonSerializable(typeof(EarthApiResponse<ItemsCatalog>))]
[JsonSerializable(typeof(EarthApiResponse<RecipesCatalog>))]
[JsonSerializable(typeof(EarthApiResponse<JournalCatalog>))]
[JsonSerializable(typeof(EarthApiResponse<UtilityBlocksResponse>))]
[JsonSerializable(typeof(EarthApiResponse<TokensResponse>))]
[JsonSerializable(typeof(EarthApiResponse<RedeemedPlayerTokenResponse>))]
[JsonSerializable(typeof(EarthApiResponse<Boosts>))]
[JsonSerializable(typeof(EarthApiResponse<List<OwnedBuildplate>>))]
[JsonSerializable(typeof(EarthApiResponse<NFCBoost[]>))]
[JsonSerializable(typeof(EarthApiResponse<FeatureFlags>))]
[JsonSerializable(typeof(EarthApiResponse<SettingsResponse>))]
[JsonSerializable(typeof(EarthApiResponse<JournalRecord>))]
[JsonSerializable(typeof(EarthApiResponse<ProductInfo>))]
[JsonSerializable(typeof(EarthApiResponse<int>))]
[JsonSerializable(typeof(EarthApiResponse<SplitRubies>))]
[JsonSerializable(typeof(EarthApiResponse<ResourcePackResponse[]>))]
[JsonSerializable(typeof(EarthApiResponse<SignInResponse>))]
[JsonSerializable(typeof(EarthApiResponse<ActiveLocation[]>))]
[JsonSerializable(typeof(EarthApiResponse<ActiveLocation>))]
[JsonSerializable(typeof(EarthApiResponse<HotbarItem?[]>))]
[JsonSerializable(typeof(EarthApiResponse<List<StoreItemInfo>>))]
[JsonSerializable(typeof(EarthApiResponse<BoostActivationResult>))]
[JsonSerializable(typeof(EarthApiResponse<BuildplateInstance>))]
[JsonSerializable(typeof(EarthApiResponse<SharedBuildplate>))]
[JsonSerializable(typeof(EarthApiResponse<string>))]
[JsonSerializable(typeof(EarthApiResponse<CraftingSlot>))]
[JsonSerializable(typeof(EarthApiResponse<SmeltingSlot>))]
[JsonSerializable(typeof(EarthApiResponse<CollectItemsResponse>))]
[JsonSerializable(typeof(EarthApiResponse<FinishPrice>))]
[JsonSerializable(typeof(EarthApiResponse<object>))]
[JsonSerializable(typeof(ActiveLocation))]
[JsonSerializable(typeof(ActiveLocation[]))]
[JsonSerializable(typeof(ActivateScrollRequest))]
[JsonSerializable(typeof(ScrollLimitErrorResponse))]
[JsonSerializable(typeof(BoostActivationResult))]
[JsonSerializable(typeof(Boosts))]
[JsonSerializable(typeof(BuildplateInstance))]
[JsonSerializable(typeof(EncounterInstanceRequest))]
[JsonSerializable(typeof(JoinMultiplayerInstanceRequest))]
[JsonSerializable(typeof(SharedBuildplateInstanceRequest))]
[JsonSerializable(typeof(ChallengeRecord))]
[JsonSerializable(typeof(ChallengesResponse))]
[JsonSerializable(typeof(CraftingSlot))]
[JsonSerializable(typeof(Dictionary<Guid, EncounterState>))]
[JsonSerializable(typeof(Dictionary<string, object>))]
[JsonSerializable(typeof(FeatureFlags))]
[JsonSerializable(typeof(SettingsResponse))]
[JsonSerializable(typeof(ExpectedPurchasePriceR))]
[JsonSerializable(typeof(FinishPrice))]
[JsonSerializable(typeof(HotbarItem[]))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(SetHotbarRequestItem[]))]
[JsonSerializable(typeof(InventoryResponse))]
[JsonSerializable(typeof(ItemsCatalog))]
[JsonSerializable(typeof(JournalCatalog))]
[JsonSerializable(typeof(JournalRecord))]
[JsonSerializable(typeof(List<OwnedBuildplate>))]
[JsonSerializable(typeof(List<StoreItemInfo>))]
[JsonSerializable(typeof(NFCBoost[]))]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(GetProductInfoRequest))]
[JsonSerializable(typeof(ProductInfo))]
[JsonSerializable(typeof(ProfileResponse))]
[JsonSerializable(typeof(RecipesCatalog))]
[JsonSerializable(typeof(ResourcePackResponse[]))]
[JsonSerializable(typeof(SharedBuildplate))]
[JsonSerializable(typeof(SigninRequest))]
[JsonSerializable(typeof(SignInResponse))]
[JsonSerializable(typeof(SmeltingSlot))]
[JsonSerializable(typeof(SplitRubies))]
[JsonSerializable(typeof(PurchaseItemRequest))]
[JsonSerializable(typeof(StoreItemInfoRequest[]))]
[JsonSerializable(typeof(RedeemTappableResponse))]
[JsonSerializable(typeof(TappableRequest))]
[JsonSerializable(typeof(TappablesResponse))]
[JsonSerializable(typeof(Token))]
[JsonSerializable(typeof(TokensResponse))]
[JsonSerializable(typeof(RedeemedPlayerTokenResponse))]
[JsonSerializable(typeof(CollectItemsResponse))]
[JsonSerializable(typeof(StartRequestCrafting))]
[JsonSerializable(typeof(StartRequestSmelting))]
[JsonSerializable(typeof(UtilityBlocksResponse))]
[JsonSerializable(typeof(TappablesManager.ActiveTileNotification))]
[JsonSerializable(typeof(TappablesManager.ActiveTileResponse))]
[JsonSerializable(typeof(TappablesManager.Tappable[]))]
[JsonSerializable(typeof(TappablesManager.Encounter[]))]
[JsonSerializable(typeof(TappablesManager.Tappable.RarityE), TypeInfoPropertyName = "TappableRarity")]
[JsonSerializable(typeof(TappablesManager.Encounter.RarityE), TypeInfoPropertyName = "EncounterRarity")]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}
