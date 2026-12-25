namespace Solace.AuthServer.Utils;

internal static partial class DataSeedUtils
{
    internal readonly record struct SeedResult(
        bool Changed,
        int Inserted,
        int Updated,
        int Removed,
        int SkippedModified,
        int SkippedDeleted
    );

    private const string UserModifiedSentinel = "__user_modified__";

    private const string PlayfabItemEntityType = "Item";
    private const string PlayfabTabEntityType = "Tab";

    private const string EarthSeasonEntityType = "Season";
    private const string EarthChallengeEntityType = "Challenge";
    private const string EarthAssetEntityType = "Asset";
    private const string EarthTranslationEntityType = "Translation";

    private static readonly string[] EarthChallengeEntityTypes =
    [
        EarthSeasonEntityType,
        EarthChallengeEntityType,
        EarthAssetEntityType,
        EarthTranslationEntityType,
    ];

    public const string PlayfabDataSeedKey = "PlayfabData";
    public const string ChallengesDataSeedKey = "ChallengesData";
}
