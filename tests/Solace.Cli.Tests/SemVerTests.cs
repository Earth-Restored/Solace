using Solace.Cli.Models;

namespace Solace.Cli.Tests;

public sealed class SemVerTests
{
    [Test]
    [Arguments("1.2.3", 1, 2, 3, null)]
    [Arguments("v2.0.1-pre.9+build.123", 2, 0, 1, "pre.9")]
    [Arguments("V0.9.0-alpha.1", 0, 9, 0, "alpha.1")]
    public async Task TryParse_ValidInputs_ParsesExpectedParts(string input, int major, int minor, int patch, string? prerelease)
    {
        var ok = SemVer.TryParse(input, out var version);

        await Assert.That(ok).IsTrue();
        await Assert.That(version.Major).IsEqualTo(major);
        await Assert.That(version.Minor).IsEqualTo(minor);
        await Assert.That(version.Patch).IsEqualTo(patch);
        await Assert.That(version.Prerelease).IsEqualTo(prerelease);
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("1.2")]
    [Arguments("01.2.3")]
    [Arguments("1.2.3-01")]
    [Arguments("1.2.3-")]
    [Arguments("1.2.3+")]
    [Arguments("abc")]
    public async Task TryParse_InvalidInputs_ReturnsFalse(string? input)
        => await Assert.That(SemVer.TryParse(input, out _)).IsFalse();

    [Test]
    public async Task CompareTo_And_IsCliCompatible_FollowsSemVerPrecedence()
    {
        await Assert.That(SemVer.TryParse("1.0.0-alpha.1", out var alpha1)).IsTrue();
        await Assert.That(SemVer.TryParse("1.0.0-alpha.2", out var alpha2)).IsTrue();
        await Assert.That(SemVer.TryParse("1.0.0-alpha.10", out var alpha10)).IsTrue();
        await Assert.That(SemVer.TryParse("1.0.0-beta.1", out var beta1)).IsTrue();
        await Assert.That(SemVer.TryParse("1.0.0", out var release)).IsTrue();
        await Assert.That(SemVer.TryParse("0.9.9", out var legacy)).IsTrue();

        await Assert.That(alpha1.CompareTo(alpha2)).IsLessThan(0);
        await Assert.That(alpha2.CompareTo(alpha10)).IsLessThan(0);
        await Assert.That(alpha10.CompareTo(beta1)).IsLessThan(0);
        await Assert.That(beta1.CompareTo(release)).IsLessThan(0);
        await Assert.That(release.IsCliCompatible).IsTrue();
        await Assert.That(legacy.IsCliCompatible).IsFalse();
    }
}
