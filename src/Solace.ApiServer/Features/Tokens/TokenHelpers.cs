using Rewards = Solace.ApiServer.Utils.Rewards;
using Solace.ApiServer.Services;
using Solace.ApiServer.Types.Common;
using Solace.Db.Earth.Models.Player;

namespace Solace.ApiServer.Features.Tokens;

internal static class TokenHelpers
{
    public static Token TokenToApiResponse(TokenEF token)
    {
        Dictionary<string, object> properties = [with(StringComparer.Ordinal)];
        switch (token)
        {
            case JournalItemUnlockedTokenEF journalItemUnlocked:
                properties["itemid"] = journalItemUnlocked.ItemId.ToString();
                break;
            case FTUESeasonsTokenEF ftueSeasons:
                properties["seasonId"] = ftueSeasons.SeasonId.ToString();
                break;
            case NewSeasonNotificationTokenEF newSeason:
                properties["seasonId"] = newSeason.SeasonId.ToString();
                break;
            case ChallengeProgressTokenEF challengeProgress:
                properties["challengeid"] = challengeProgress.ChallengeId.ToString();
                properties["challengereferenceid"] = (challengeProgress.ReferenceId != Guid.Empty ? challengeProgress.ReferenceId : challengeProgress.ChallengeId).ToString();
                properties["category"] = challengeProgress.Category.ToString().ToLowerInvariant();
                properties["currentcount"] = challengeProgress.CurrentCount;
                properties["previouscount"] = challengeProgress.PreviousCount;
                properties["totalthreshold"] = challengeProgress.TotalThreshold;
                properties["percentcomplete"] = ChallengeService.ComputePercentComplete(challengeProgress.CurrentCount, challengeProgress.TotalThreshold, zeroThresholdFallback: 100);
                break;
            case ChallengeCompleteTokenEF challengeComplete:
                properties["challengeid"] = challengeComplete.ChallengeId.ToString();
                if (challengeComplete.ExpirationTime.HasValue)
                {
                    properties["expirationtimeutc"] = challengeComplete.ExpirationTime.Value.ToString("O");
                }

                break;
            case AdventureRewardTokenEF adventureReward:
                properties["instanceId"] = adventureReward.InstanceId.ToString();
                properties["playerDied"] = adventureReward.PlayerDied;
                break;
        }

        var rewards = token switch
        {
            LevelUpTokenEF levelUp => Rewards.FromDBRewardsModel(levelUp.Rewards).SetLevel(levelUp.Level),
            AdventureRewardTokenEF adventureReward => Rewards.FromDBRewardsModel(adventureReward.Rewards),
            _ => new Rewards(),
        };

        var lifetime = token switch
        {
            LevelUpTokenEF => TokenLifetime.TRANSIENT,
            JournalItemUnlockedTokenEF => TokenLifetime.PERSISTENT,
            FTUESeasonsTokenEF => TokenLifetime.PERSISTENT,
            NewSeasonNotificationTokenEF => TokenLifetime.TRANSIENT,
            OOBESeasonChallengeSelectedTokenEF => TokenLifetime.TRANSIENT,
            ChallengeProgressTokenEF => TokenLifetime.TRANSIENT,
            ChallengeCompleteTokenEF => TokenLifetime.PERSISTENT,
            AdventureRewardTokenEF => TokenLifetime.PERSISTENT,
            _ => throw new InvalidDataException($"Unknown Token type '{token?.GetType()?.ToString() ?? null}'"),
        };

        return new Token(
            TokenType.FromDb(token),
            properties,
            rewards.ToApiResponse(),
            lifetime
        );
    }
}
