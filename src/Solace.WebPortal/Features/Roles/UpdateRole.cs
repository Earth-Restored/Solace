using System.Globalization;
using System.Security.Claims;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Roles;
using Solace.WebPortal.Data;
using Solace.WebPortal.Features.Common;

namespace Solace.WebPortal.Features.Roles;

[Handler]
[MapPut("")]
[MapGroup<RolesGroup>]
[Authorize(Policy = Permissions.EditRoles)]
public static partial class UpdateRole
{
    private static async ValueTask<Results<Ok, NotFound<string>, BadRequest<string>, BadRequest<IEnumerable<IdentityError>>>> HandleAsync(
        UpdateRoleCommand command,
        RoleManager<ApplicationRole> roleManager,
        ApplicationDbContext webPortalDb,
        IHttpContextAccessor httpContextAccessor,
        CancellationToken cancellationToken)
    {
        var role = await roleManager.FindByIdAsync(command.Id.ToString(CultureInfo.InvariantCulture));
        if (role is null)
        {
            return TypedResults.NotFound($"Role with ID {command.Id} not found.");
        }

        var currentUserMinPosition = await UserUtils.GetMinimumRolePosition(roleManager, httpContextAccessor);

        if (role.Position <= currentUserMinPosition)
        {
            return TypedResults.BadRequest("Cannot update role.");
        }

        if (role.Name != command.Name)
        {
            var existingRole = await roleManager.FindByNameAsync(command.Name);
            if (existingRole is not null && existingRole.Id != role.Id)
            {
                return TypedResults.BadRequest($"A role with the name '{command.Name}' already exists.");
            }
        }

        var currentClaims = await roleManager.GetClaimsAsync(role);
        var currentPermissionClaims = currentClaims.Where(c => c.Type == "Permission").ToList();

        if (!UserUtils.CanManageRolePermissions(
            httpContextAccessor.HttpContext?.User,
            command.Permissions,
            currentPermissionClaims.Select(claim => claim.Value),
            role.IsBuiltIn,
            out var permissionError))
        {
            return TypedResults.BadRequest(permissionError);
        }

        if (!role.IsBuiltIn && !RoleConstants.IsValidHexColor(command.Color))
        {
            return TypedResults.BadRequest("Role color must be a valid 6-digit hex color (e.g. #99AAB5).");
        }

        var originalRoleName = role.Name;
        var requestedPermissions = command.Permissions.Distinct(StringComparer.Ordinal).ToList();
        var permissionsChanged = !currentPermissionClaims
            .Select(claim => claim.Value)
            .ToHashSet(StringComparer.Ordinal)
            .SetEquals(requestedPermissions);
        var nameChanged = !role.IsBuiltIn && !string.Equals(originalRoleName, command.Name, StringComparison.Ordinal);

        if (!role.IsBuiltIn)
        {
            role.Name = command.Name;
            role.Color = command.Color;

            var updateResult = await roleManager.UpdateAsync(role);
            if (!updateResult.Succeeded)
            {
                return TypedResults.BadRequest(updateResult.Errors);
            }
        }

        if (permissionsChanged)
        {
            foreach (var claim in currentPermissionClaims)
            {
                await roleManager.RemoveClaimAsync(role, claim);
            }

            foreach (var perm in requestedPermissions)
            {
                await roleManager.AddClaimAsync(role, new Claim("Permission", perm));
            }
        }

        if (permissionsChanged || nameChanged)
        {
            await UserUtils.RotateSecurityStampForRoleUsersAsync(webPortalDb, role.Id, cancellationToken);
        }

        return TypedResults.Ok();
    }
}
