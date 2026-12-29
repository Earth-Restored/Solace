using System.Security.Claims;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Roles;
using Solace.WebPortal.Features.Common;

namespace Solace.WebPortal.Tests;

public sealed class RoleSecurityTests
{
    private static ClaimsPrincipal CreatePrincipal(string[] roles, string[] permissions)
    {
        var claims = new List<Claim>();
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange(permissions.Select(permission => new Claim("Permission", permission)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
    }

    [Test]
    public async Task NonOwner_CannotGrantPermissionTheyDoNotHold()
    {
        var moderator = CreatePrincipal(["moderator"], [Permissions.EditRoles, Permissions.ViewUsers]);

        var allowed = UserUtils.CanManageRolePermissions(
            moderator,
            [Permissions.EditData],
            currentPermissions: null,
            isBuiltIn: false,
            out var error);

        await Assert.That(allowed).IsFalse();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task NonOwner_CannotModifyBuiltInRolePermissions()
    {
        var moderator = CreatePrincipal(["moderator"], [Permissions.EditRoles, Permissions.CreateProfile]);

        var allowed = UserUtils.CanManageRolePermissions(
            moderator,
            [Permissions.CreateProfile],
            currentPermissions: [Permissions.CreateProfile],
            isBuiltIn: true,
            out var error);

        await Assert.That(allowed).IsFalse();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task UnknownPermission_IsRejectedEvenForOwner()
    {
        var owner = CreatePrincipal([RoleConstants.Owner], [.. Permissions.All]);

        var allowed = UserUtils.CanManageRolePermissions(
            owner,
            ["nonexistent.permission"],
            currentPermissions: null,
            isBuiltIn: false,
            out var error);

        await Assert.That(allowed).IsFalse();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task NonOwner_CanManagePermissionsTheyHoldOnCustomRole()
    {
        var moderator = CreatePrincipal(["moderator"], [Permissions.EditRoles, Permissions.ViewUsers]);

        var allowed = UserUtils.CanManageRolePermissions(
            moderator,
            [Permissions.ViewUsers],
            currentPermissions: [],
            isBuiltIn: false,
            out var error);

        await Assert.That(allowed).IsTrue();
        await Assert.That(error).IsNull();
    }

    [Test]
    public async Task Owner_CanModifyBuiltInRolePermissions()
    {
        var owner = CreatePrincipal([RoleConstants.Owner], [.. Permissions.All]);

        var allowed = UserUtils.CanManageRolePermissions(
            owner,
            [Permissions.CreateProfile],
            currentPermissions: [],
            isBuiltIn: true,
            out var error);

        await Assert.That(allowed).IsTrue();
        await Assert.That(error).IsNull();
    }

    [Test]
    public async Task RoleHexColor_ValidatesAndSanitizesCssInjectionPayloads()
    {
        await Assert.That(RoleConstants.IsValidHexColor("#99AAB5")).IsTrue();
        await Assert.That(RoleConstants.IsValidHexColor("#00ffaa")).IsTrue();
        await Assert.That(RoleConstants.SanitizeHexColor("#1A2b3C")).IsEqualTo("#1A2b3C");

        await Assert.That(RoleConstants.IsValidHexColor(null)).IsFalse();
        await Assert.That(RoleConstants.IsValidHexColor("")).IsFalse();
        await Assert.That(RoleConstants.IsValidHexColor("#fff")).IsFalse();
        await Assert.That(RoleConstants.IsValidHexColor("99AAB5")).IsFalse();
        await Assert.That(RoleConstants.IsValidHexColor("#GGGGGG")).IsFalse();
        await Assert.That(RoleConstants.IsValidHexColor("#000000; background: url(https://evil.example)")).IsFalse();
        await Assert.That(RoleConstants.SanitizeHexColor("red; position: fixed")).IsEqualTo(RoleConstants.DefaultColor);
    }
}
