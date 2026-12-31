using System.Security.Claims;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>
/// What a console user may do. Every user gets a base set from their access plan (one of the built-in
/// roles, or a custom <see cref="AccessPlan"/>), then per-user "allow" and "block" lists adjust it.
/// Settings, users, access plans, API keys and disaster recovery are never grantable: they stay with Admins.
/// </summary>
public static class Permissions
{
    /// <param name="Needs">Permissions this one is useless without. They are added and removed together.</param>
    /// <param name="FleetWide">Affects every device, so it is off for users limited to device groups.</param>
    public record Info(string Key, string Group, string Label, string Hint, string[] Needs, bool FleetWide = false);

    public const string Location = "location.view", Activity = "activity.view", Alerts = "alerts.view", Compliance = "compliance.view",
        Policies = "policies.view", Library = "library.view", Schedules = "schedules.view", Enrollment = "enrollment.view",
        Reports = "reports.view", AuditLog = "audit.view",
        CmdBasic = "cmd.basic", CmdLocate = "cmd.locate", CmdPasscode = "cmd.passcode", CmdReboot = "cmd.reboot", CmdLost = "cmd.lost",
        CmdScreen = "cmd.screen", CmdApps = "cmd.apps", CmdKiosk = "cmd.kiosk", CmdWipe = "cmd.wipe", Broadcast = "broadcast.send",
        AlertsAck = "alerts.ack", Portal = "portal.manage",
        DevicesEdit = "devices.edit", DevicesDelete = "devices.delete", PoliciesAssign = "policies.assign", PoliciesManage = "policies.manage",
        ComplianceManage = "compliance.manage", GeofencesManage = "geofences.manage", GroupsManage = "groups.manage",
        SchedulesManage = "schedules.manage", LibraryManage = "library.manage", EnrollmentManage = "enrollment.manage";

    const string See = "View", Act = "Phone actions", Manage = "Manage";

    public static readonly Info[] All =
    {
        new(Location, See, "Location and maps", "Fleet map, geofences, and each phone's location and history", []),
        new(Activity, See, "Apps and screen time", "Installed apps, app history and time per app", []),
        new(Alerts, See, "Alerts", "The alerts page and the alerts on the overview", []),
        new(Compliance, See, "Compliance", "Rules, and which phones break them", []),
        new(Policies, See, "Policies", "Policy settings, including Wi-Fi details in them", []),
        new(Library, See, "Apps and content library", "Uploaded APKs and files, with download", []),
        new(Schedules, See, "Scheduled tasks", "Which tasks run and when", []),
        new(Enrollment, See, "Enrollment codes", "See and use the codes that add new phones", []),
        new(Reports, See, "Reports", "Fleet reports and CSV downloads", []),
        new(AuditLog, See, "Audit log", "Who did what in the console", [], true),

        new(CmdBasic, Act, "Sync, lock, ring and message", "Everyday support commands", []),
        new(CmdLocate, Act, "Locate now", "Ask a phone for its position", [Location]),
        new(CmdPasscode, Act, "Reset passcode", "Set or remove the screen lock", []),
        new(CmdReboot, Act, "Reboot", "Restart a phone", []),
        new(CmdLost, Act, "Lost mode", "Lock a lost phone with a message", []),
        new(CmdScreen, Act, "Remote screen view", "The phone's user must agree each time", []),
        new(CmdApps, Act, "Install and remove apps", "Also hide apps, clear app data and push files", [Library, Activity]),
        new(CmdKiosk, Act, "Kiosk mode", "Lock a phone to chosen apps", [Activity]),
        new(CmdWipe, Act, "Factory reset and remove management", "Erases the phone or ends management", []),
        new(Broadcast, Act, "Send to many phones", "Broadcast, and actions on several selected phones", []),
        new(AlertsAck, Act, "Acknowledge alerts", "Mark alerts as handled", [Alerts]),
        new(Portal, Act, "Self-service codes", "A code for the self-service page, which shows the phone's location", [Location]),

        new(DevicesEdit, Manage, "Edit devices", "Name, group, owner, tags, notes and SIM changes", []),
        new(DevicesDelete, Manage, "Delete device records", "Removes a phone's history from the console", []),
        new(PoliciesAssign, Manage, "Assign policies", "Choose which policy a phone uses", [Policies]),
        new(PoliciesManage, Manage, "Create and change policies", "Changes reach every phone on the policy", [Policies], true),
        new(ComplianceManage, Manage, "Change compliance rules", "Including automatic actions this user may send", [Compliance], true),
        new(GeofencesManage, Manage, "Change geofences", "Create, edit and delete zones", [Location], true),
        new(GroupsManage, Manage, "Change smart groups", "Create, edit and delete live groups", [], true),
        new(SchedulesManage, Manage, "Change scheduled tasks", "Only with commands this user may send", [Schedules], true),
        new(LibraryManage, Manage, "Upload apps and content", "Add and delete APKs and files", [Library], true),
        new(EnrollmentManage, Manage, "Create enrollment codes", "Create, revoke and delete codes", [Enrollment], true),
    };

    static readonly Dictionary<string, Info> ByKey = All.ToDictionary(p => p.Key);

    // An enrollment code is a key, not just something to read: whoever has it can add a phone. So a viewer does not get it.
    static readonly string[] ViewerSet = All.Where(p => p.Group == See && p.Key != Enrollment).Select(p => p.Key).ToArray();
    static readonly string[] HelpdeskSet = ViewerSet.Concat([Enrollment, CmdBasic, CmdLocate, CmdPasscode, CmdReboot, CmdLost, CmdScreen, Broadcast, AlertsAck, Portal]).ToArray();

    /// <summary>The permissions of a built-in role. An unknown role gets nothing.</summary>
    public static IReadOnlyCollection<string> ForRole(string role) => role switch
    {
        Roles.Admin => ByKey.Keys,
        Roles.Helpdesk => HelpdeskSet,
        Roles.Viewer => ViewerSet,
        _ => []
    };

    public static string[] Split(string? csv) =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(ByKey.ContainsKey).Distinct().ToArray();

    /// <summary>Known keys only, in catalog order, ready to store. Null when empty.</summary>
    public static string? Join(IEnumerable<string>? keys)
    {
        var set = (keys ?? []).ToHashSet();
        var csv = string.Join(",", All.Where(p => set.Contains(p.Key)).Select(p => p.Key));
        return csv == "" ? null : csv;
    }

    /// <summary>Adds whatever the given permissions depend on.</summary>
    public static HashSet<string> WithNeeds(IEnumerable<string> keys)
    {
        var set = keys.Where(ByKey.ContainsKey).ToHashSet();
        foreach (var k in set.ToList()) set.UnionWith(ByKey[k].Needs);
        return set;
    }

    /// <summary>The final answer for one user. Block beats allow, and a permission whose dependency is missing is dropped.</summary>
    public static HashSet<string> Effective(AdminUser u, AccessPlan? plan)
    {
        if (u.Role == Roles.Admin) return ByKey.Keys.ToHashSet();
        // A plan that no longer exists grants nothing.
        var set = (u.AccessPlanId == null ? ForRole(u.Role) : Split(plan?.Permissions)).ToHashSet();
        set.UnionWith(WithNeeds(Split(u.AllowPermissions)));
        set.ExceptWith(Split(u.BlockPermissions));
        if (!string.IsNullOrWhiteSpace(u.AllowedGroups)) set.RemoveWhere(k => ByKey[k].FleetWide);
        set.RemoveWhere(k => ByKey[k].Needs.Any(n => !set.Contains(n)));
        return set;
    }

    public static async Task<HashSet<string>> Load(MdmDb db, AdminUser u) =>
        Effective(u, u.AccessPlanId == null ? null : await db.AccessPlans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == u.AccessPlanId));

    // ---- On the signed-in principal ----
    const string PermClaim = "perms";

    /// <summary>
    /// Replaces the permissions carried by the principal. Called on every request with fresh values from the
    /// database, so a change by an admin takes effect at once and nothing in the cookie is trusted.
    /// </summary>
    public static ClaimsPrincipal With(ClaimsPrincipal user, IEnumerable<string> perms)
    {
        var old = (ClaimsIdentity)user.Identity!;
        var id = new ClaimsIdentity(old.Claims.Where(c => c.Type != PermClaim), old.AuthenticationType, old.NameClaimType, old.RoleClaimType);
        id.AddClaim(new Claim(PermClaim, string.Join(",", perms)));
        return new ClaimsPrincipal(id);
    }

    public static bool Can(this ClaimsPrincipal user, string permission) =>
        user.Role() == Roles.Admin || (user.FindFirstValue(PermClaim) ?? "").Split(',').Contains(permission);

    /// <summary>The permission needed to send a command. Unknown commands map to null, which only Admins may send.</summary>
    public static string? ForCommand(string type) => type.ToUpperInvariant() switch
    {
        CommandTypes.Sync or CommandTypes.Lock or CommandTypes.Ring or CommandTypes.Message => CmdBasic,
        CommandTypes.Locate => CmdLocate,
        CommandTypes.ResetPassword => CmdPasscode,
        CommandTypes.Reboot => CmdReboot,
        CommandTypes.LostModeOn or CommandTypes.LostModeOff => CmdLost,
        CommandTypes.RemoteViewOn or CommandTypes.RemoteViewOff => CmdScreen,
        CommandTypes.InstallApp or CommandTypes.UninstallApp or CommandTypes.HideApp or CommandTypes.UnhideApp
            or CommandTypes.ClearAppData or CommandTypes.PushFile => CmdApps,
        CommandTypes.KioskOn or CommandTypes.KioskOff => CmdKiosk,
        CommandTypes.Wipe or CommandTypes.Retire => CmdWipe,
        _ => null
    };

    public static bool MaySend(this ClaimsPrincipal user, string type) =>
        user.Role() == Roles.Admin || (ForCommand(type) is { } p && user.Can(p));

    /// <summary>A compliance rule's automatic action counts as sending that command.</summary>
    public static bool MayUseAction(this ClaimsPrincipal user, string action) => action switch
    {
        ComplianceActions.Alert => true,
        ComplianceActions.LostMode => user.MaySend(CommandTypes.LostModeOn),
        _ => user.MaySend(action)
    };
}
