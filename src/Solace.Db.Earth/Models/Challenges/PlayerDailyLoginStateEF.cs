namespace Solace.Db.Earth.Models.Challenges;

public sealed class PlayerDailyLoginStateEF
{
    public Guid ProfileId { get; set; }
    public ProfileEF Profile { get; set; } = null!;

    public Guid CurrentCycleId { get; set; }

    public Guid RootInstanceId { get; set; }

    // 0..7
    public int CurrentDay { get; set; }

    public DateOnly? LastLoginDateUtc { get; set; }
}
