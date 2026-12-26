using System.Security.Claims;

namespace Solace.WebPortal.Common.Tests;

public sealed class PermissionsAndClaimsTests
{
    [Test]
    public async Task Permissions_AllAndAllWithInfo_AreUniqueAndDocumented()
    {
        await Assert.That(Permissions.All.Length).IsGreaterThan(0);
        await Assert.That(Permissions.All.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(Permissions.All.Length);
        await Assert.That(Permissions.AllWithInfo.Length).IsEqualTo(Permissions.All.Length);

        foreach (var info in Permissions.AllWithInfo)
        {
            await Assert.That(Permissions.Exists(info.Name)).IsTrue();
            await Assert.That(info.Category).IsNotEmpty();
            await Assert.That(info.Description).IsNotEmpty();
        }

        await Assert.That(Permissions.Exists("nonexistent.permission")).IsFalse();
    }

    [Test]
    public async Task ClaimsPrincipalExtensions_HasPermission_And_GetIdLong()
    {
        ClaimsPrincipal? nullPrincipal = null;
        await Assert.That(nullPrincipal.HasPermission(Permissions.ViewUsers)).IsFalse();
        await Assert.That(() => nullPrincipal.GetIdLong()).Throws<UnauthorizedAccessException>();

        var validPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "1234567890"),
            new Claim("Permission", Permissions.ViewUsers),
        ]));

        await Assert.That(validPrincipal.HasPermission(Permissions.ViewUsers)).IsTrue();
        await Assert.That(validPrincipal.HasPermission(Permissions.DeleteUsers)).IsFalse();
        await Assert.That(validPrincipal.GetIdLong()).IsEqualTo(1234567890L);

        var nonNumericPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "not-a-long"),
        ]));
        await Assert.That(() => nonNumericPrincipal.GetIdLong()).Throws<UnauthorizedAccessException>();
    }
}
