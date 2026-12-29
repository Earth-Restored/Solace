using Solace.ApiServer.Features.Tappables;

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
}
