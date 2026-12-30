using Solace.ApiServer.Features.Tappables;
using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Tests;

public sealed class TappablesCoordinateTests
{
    [Test]
    [Arguments(double.NaN, 0.0, false)]
    [Arguments(0.0, double.PositiveInfinity, false)]
    [Arguments(90.0, 0.0, false)]
    [Arguments(-90.0, 0.0, false)]
    [Arguments(85.1, 0.0, false)]
    [Arguments(0.0, 181.0, false)]
    [Arguments(0.0, -181.0, false)]
    [Arguments(0.0, 0.0, true)]
    [Arguments(50.0755, 14.4378, true)]
    public async Task IsValidCoordinate_ValidatesWebMercatorBounds(double lat, double lon, bool expected)
        => await Assert.That(GetTappables.IsValidCoordinate(lat, lon)).IsEqualTo(expected);

    [Test]
    public async Task IsEncounterValidFor_EnforcesExpiryAndProximityWithBoostRadius()
    {
        var spawnTime = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var encounter = new TappablesManager.Encounter(
            Id: Guid.NewGuid(),
            Lat: 50.0755f,
            Lon: 14.4378f,
            SpawnTime: spawnTime,
            ValidFor: TimeSpan.FromMinutes(10),
            Icon: "icon",
            Rarity: TappablesManager.Encounter.RarityE.COMMON,
            EncounterBuildplateId: Guid.NewGuid());

        // Valid within time window and close by
        await Assert.That(TappablesManager.IsEncounterValidFor(encounter, spawnTime.AddMinutes(5), 50.0755f, 14.4378f)).IsTrue();

        // Expired encounter rejected even at exact coordinate
        await Assert.That(TappablesManager.IsEncounterValidFor(encounter, spawnTime.AddMinutes(10), 50.0755f, 14.4378f)).IsFalse();

        // Too far away (e.g. ~111 km north) rejected
        await Assert.That(TappablesManager.IsEncounterValidFor(encounter, spawnTime.AddMinutes(5), 51.0755f, 14.4378f)).IsFalse();

        // ~100m north: rejected without radius boost (> 75m), allowed with +35m boost (<= 110m)
        const float lat100mNorth = 50.0764f;
        await Assert.That(TappablesManager.IsEncounterValidFor(encounter, spawnTime.AddMinutes(5), lat100mNorth, 14.4378f, extraRadiusMeters: 0)).IsFalse();
        await Assert.That(TappablesManager.IsEncounterValidFor(encounter, spawnTime.AddMinutes(5), lat100mNorth, 14.4378f, extraRadiusMeters: 35)).IsTrue();
    }
}
