using Solace.Common;

namespace Solace.Db.Earth.Models.Player;

public sealed class BoostsEF : IEntityWithId<Guid>
{
    public required Guid Id { get; set; }

    public ProfileEF Profile { get; set; } = null!;

    public ActiveBoost?[] ActiveBoosts { get; set; } = new ActiveBoost[5];

    public ActiveMiniFig?[] ActiveMiniFigs { get; set; } = new ActiveMiniFig[5];

    public Dictionary<string, Dictionary<string, MiniFigRecord>> MiniFigRecords { get; set; } = [with(StringComparer.Ordinal)];

    public ActiveBoost? Get(Guid instanceId)
        => ActiveBoosts.FirstOrDefault(activeBoost => activeBoost is not null && activeBoost.InstanceId == instanceId);

    public ActiveMiniFig? GetMiniFig(Guid instanceId)
        => ActiveMiniFigs.FirstOrDefault(activeMiniFig => activeMiniFig is not null && activeMiniFig.InstanceId == instanceId);

    public IEnumerable<ActiveBoost> Prune(DateTimeOffset currentTime)
    {
        for (var index = 0; index < ActiveBoosts.Length; index++)
        {
            var activeBoost = ActiveBoosts[index];
            if (activeBoost is not null && activeBoost.StartTime + activeBoost.Duration <= currentTime)
            {
                ActiveBoosts[index] = null;
                yield return activeBoost;
            }
        }
    }

    public IEnumerable<ActiveMiniFig> PruneMiniFigs(DateTimeOffset currentTime)
    {
        for (var index = 0; index < ActiveMiniFigs.Length; index++)
        {
            var activeMiniFig = ActiveMiniFigs[index];
            if (activeMiniFig is not null && activeMiniFig.StartTime + activeMiniFig.Duration <= currentTime)
            {
                ActiveMiniFigs[index] = null;
                yield return activeMiniFig;
            }
        }
    }

    public sealed record ActiveBoost(
        Guid InstanceId,
        Guid ItemId,
        DateTimeOffset StartTime,
        TimeSpan Duration
    ) : ICloneable<ActiveBoost>
    {
        public ActiveBoost DeepCopy()
            => new(this);
    }

    public sealed record ActiveMiniFig(
        Guid InstanceId,
        string ProductId,
        DateTimeOffset StartTime,
        TimeSpan Duration
    ) : ICloneable<ActiveMiniFig>
    {
        public ActiveMiniFig DeepCopy()
            => new(this);
    }

    public sealed record MiniFigRecord(
        DateTimeOffset LastActivated,
        DateTimeOffset NextActivation
    );
}
