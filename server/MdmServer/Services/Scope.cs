using System.Security.Claims;
using MdmServer.Data;

namespace MdmServer.Services;

/// <summary>Limits users with AllowedGroups to the devices in those groups.</summary>
public static class Scope
{
    public const string GroupsClaim = "allowed_groups";

    public static string[]? Groups(ClaimsPrincipal user)
    {
        var v = user.FindFirstValue(GroupsClaim);
        if (string.IsNullOrWhiteSpace(v)) return null;
        return v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static IQueryable<Device> Filter(this IQueryable<Device> q, ClaimsPrincipal user)
    {
        var groups = Groups(user);
        return groups == null ? q : q.Where(d => d.Group != null && groups.Contains(d.Group));
    }

    public static bool CanAccess(this ClaimsPrincipal user, Device? d)
    {
        if (d == null) return false;
        var groups = Groups(user);
        return groups == null || (d.Group != null && groups.Contains(d.Group));
    }

    public static bool CanSeeGroup(this ClaimsPrincipal user, string? group)
    {
        var groups = Groups(user);
        return groups == null || (group != null && groups.Contains(group));
    }

    public static string Role(this ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Role) ?? Roles.Viewer;
}
