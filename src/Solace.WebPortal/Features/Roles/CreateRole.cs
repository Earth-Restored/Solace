using System.Security.Claims;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Roles;
using Solace.WebPortal.Data;
using Solace.WebPortal.Features.Common;

namespace Solace.WebPortal.Features.Roles;

[Handler]
[MapPost("/api/roles")]
[Authorize(Policy = Permissions.EditRoles)]
public static partial class CreateRole
{
    private static async ValueTask<Results<BadRequest<string>, Ok>> HandleAsync(
        CreateRoleCommand command,
        RoleManager<ApplicationRole> roleManager,
        IHttpContextAccessor httpContextAccessor,
        CancellationToken cancellationToken)
    {
        var httpUser = httpContextAccessor.HttpContext?.User;
        if (!UserUtils.CanManageRolePermissions(httpUser, command.Permissions, currentPermissions: null, isBuiltIn: false, out var permissionError))
        {
            return TypedResults.BadRequest(permissionError);
        }

        var currentUserMinPosition = await UserUtils.GetMinimumRolePosition(roleManager, httpContextAccessor);
        var roleCount = await roleManager.Roles.CountAsync(cancellationToken);
        var newPosition = roleCount - 1;
        if (httpUser?.IsInRole(RoleConstants.Owner) is not true && newPosition <= currentUserMinPosition)
        {
            return TypedResults.BadRequest("Cannot create a role at or above your own hierarchy position.");
        }

        if (!RoleConstants.IsValidHexColor(command.Color))
        {
            return TypedResults.BadRequest("Role color must be a valid 6-digit hex color (e.g. #99AAB5).");
        }

        if (await roleManager.RoleExistsAsync(command.Name))
        {
            return TypedResults.BadRequest($"Role '{command.Name}' already exists.");
        }

        var role = new ApplicationRole
        {
            Name = command.Name.Trim(),
            Color = command.Color,
            Position = newPosition,
        };

        var result = await roleManager.CreateAsync(role);
        if (!result.Succeeded)
        {
            return TypedResults.BadRequest("An error occured while creating the role.");
        }

        foreach (var perm in command.Permissions.Distinct(StringComparer.Ordinal))
        {
            await roleManager.AddClaimAsync(role, new Claim("Permission", perm));
        }

        return TypedResults.Ok();
    }
}