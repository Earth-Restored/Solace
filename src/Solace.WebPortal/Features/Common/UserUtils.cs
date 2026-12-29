using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Roles;
using Solace.WebPortal.Data;

namespace Solace.WebPortal.Features.Common;

public static class UserUtils
{
    public static async Task<int> GetMinimumRolePosition(RoleManager<ApplicationRole> roleManager, IHttpContextAccessor httpContextAccessor)
    {
        var httpUser = httpContextAccessor.HttpContext?.User;
        var currentUserRoles = httpUser?.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList() ?? [];

        if (currentUserRoles.Count == 0)
        {
            return 9999;
        }

        var minPosition = await roleManager.Roles
            .AsNoTracking()
            .Where(r => currentUserRoles.Contains(r.Name!) && r.Name != RoleConstants.Default)
            .Select(r => (int?)r.Position)
            .MinAsync();

        return minPosition ?? 9999;
    }

    public static bool CanManageRolePermissions(ClaimsPrincipal? user, IEnumerable<string> requestedPermissions, IEnumerable<string>? currentPermissions, bool isBuiltIn, [NotNullWhen(false)] out string? error)
    {
        if (user is null)
        {
            error = "Unauthorized.";
            return false;
        }

        var requestedSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var permission in requestedPermissions)
        {
            if (string.IsNullOrWhiteSpace(permission) || !Permissions.Exists(permission))
            {
                error = $"Unknown permission '{permission}'.";
                return false;
            }

            requestedSet.Add(permission);
        }

        if (user.IsInRole(RoleConstants.Owner))
        {
            error = null;
            return true;
        }

        if (isBuiltIn)
        {
            error = "Only owners can modify permissions on built-in roles.";
            return false;
        }

        var currentSet = new HashSet<string>(currentPermissions ?? [], StringComparer.Ordinal);

        foreach (var permission in requestedSet)
        {
            if (!currentSet.Contains(permission) && !user.HasPermission(permission))
            {
                error = $"Cannot grant permission '{permission}' that you do not possess.";
                return false;
            }
        }

        foreach (var permission in currentSet)
        {
            if (!requestedSet.Contains(permission) && !user.HasPermission(permission))
            {
                error = $"Cannot revoke permission '{permission}' that you do not possess.";
                return false;
            }
        }

        error = null;
        return true;
    }
}