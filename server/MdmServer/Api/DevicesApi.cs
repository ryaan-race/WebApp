using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class DevicesApi
{
    public record UpdateDeviceRequest(string? Name, string? Group, string? Notes, int? PolicyId, bool ClearPolicy = false,
        string? Tags = null, string? OwnerName = null, string? OwnerEmail = null,
        string? AssetTag = null, string? PurchaseDate = null, string? PurchasePrice = null, string? WarrantyUntil = null, string? IssueCondition = null);
    public record CommandRequest(string Type, JsonObject? Payload, string? Reason = null);
    public record BulkCommandRequest(List<Guid> DeviceIds, string Type, JsonObject? Payload);
    public record BroadcastRequest(string TargetType, string? TargetValue, string? Type, JsonObject? Payload, string? Reason = null);

    public static bool IsOnline(Device d) =>
        d.LastSeenAt.HasValue &&
        d.LastSeenAt.Value > DateTime.UtcNow.AddSeconds(-Math.Max(180, d.CheckInIntervalSeconds * 3));

    public static bool PolicyApplied(Device d) =>
        d.PolicyError == null && (d.Policy == null || d.AppliedPolicyVersion >= d.Policy.Version);

    /// <summary>Compliant = latest policy applied cleanly and no open compliance-rule violations.</summary>
    public static bool IsCompliant(Device d, ISet<Guid>? violating = null) =>
        PolicyApplied(d) && (violating == null || !violating.Contains(d.Id));

    /// <summary>Clean a comma-separated tag string: trim, drop blanks/dups (case-insensitive), store comma-joined; "" -> null.</summary>
    public static string? NormalizeTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tags = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => seen.Add(t)).ToList();
        return tags.Count == 0 ? null : string.Join(",", tags);
    }

    public static IEnumerable<string> SplitTags(string? tags) =>
        string.IsNullOrWhiteSpace(tags) ? Enumerable.Empty<string>()
        : tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static async Task<HashSet<Guid>> Violating(MdmDb db) =>
        (await db.Violations.Where(v => v.ResolvedAt == null).Select(v => v.DeviceId).Distinct().ToListAsync()).ToHashSet();

    public static object ToSummary(Device d, ISet<Guid> violating, ClaimsPrincipal user) => new
    {
        d.Id, d.Name, d.Group, d.Status, d.Manufacturer, d.Model, d.Serial, d.AndroidVersion,
        d.BatteryLevel, d.Charging, d.StorageTotal, d.StorageFree, d.LastSeenAt, d.EnrolledAt,
        d.PolicyId, PolicyName = d.Policy?.Name, d.KioskPackage, d.AgentVersion,
        Online = IsOnline(d), Compliant = IsCompliant(d, violating),
        Latitude = user.Can(Permissions.Location) ? d.Latitude : null, Longitude = user.Can(Permissions.Location) ? d.Longitude : null, d.LostMode, d.IsRooted,
        PushEnabled = d.FcmToken != null, d.IsDemo, d.Tags, d.OwnerName, d.OwnerEmail
    };

    public static object ToDetail(Device d, ISet<Guid> violating, ClaimsPrincipal user) => new
    {
        d.Id, d.Name, d.Group, d.Notes, d.Status, d.Manufacturer, d.Model, d.Serial, d.Imei, d.AndroidVersion,
        d.SdkInt, d.SecurityPatch, d.AgentVersion, d.ManagementMode, d.BatteryLevel, d.Charging,
        d.BatteryTemperatureC, d.BatteryVoltageMv, d.BatteryHealth, d.StorageTotal,
        d.StorageFree, d.RamTotal, d.WifiSsid, d.IpAddress, d.NetworkType, d.IsDeviceSecure, d.IsEncrypted,
        Latitude = user.Can(Permissions.Location) ? d.Latitude : null, Longitude = user.Can(Permissions.Location) ? d.Longitude : null,
        LocationAccuracy = user.Can(Permissions.Location) ? d.LocationAccuracy : null, LocationAt = user.Can(Permissions.Location) ? d.LocationAt : null, d.KioskPackage, d.PolicyId,
        PolicyName = d.Policy?.Name, PolicyVersion = d.Policy?.Version, d.AppliedPolicyVersion, d.PolicyError,
        d.CheckInIntervalSeconds, d.EnrolledAt, d.LastSeenAt, Online = IsOnline(d), Compliant = IsCompliant(d, violating),
        d.Tags, d.OwnerName, d.OwnerEmail,
        PolicyApplied = PolicyApplied(d), d.IsRooted, d.RootReason, d.SimInfo, SimChanged = d.SimBaseline != null && d.SimFingerprint != null && d.SimBaseline != d.SimFingerprint,
        d.LostMode, d.LostModeMessage, d.LostModePhone, d.LostModeSince, PushEnabled = d.FcmToken != null, d.FcmTokenAt,
        // The code lets its holder lock and ring the phone, so only people who may hand it out see it.
        PortalCode = user.Can(Permissions.Portal) ? d.PortalCode : null, d.IsDemo,
        d.AssetTag, d.PurchaseDate, d.PurchasePrice, d.WarrantyUntil, d.AssignedSince, d.IssueCondition,
        InstalledApps = string.IsNullOrEmpty(d.InstalledAppsJson) || !user.Can(Permissions.Activity) ? null : JsonNode.Parse(d.InstalledAppsJson)
    };

    /// <summary>Parses a yyyy-MM-dd date from the console (date input). Blank clears it.</summary>
    static DateTime? ParseDate(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var dt) ? dt : null;

    /// <summary>One command for the console. A new passcode is never sent back, and a located position needs the location permission.</summary>
    public static object ToDto(Command c, ClaimsPrincipal user) => new
    {
        c.Id, c.DeviceId, c.Type,
        Payload = c.PayloadJson == null ? null : JsonNode.Parse(Redact(JsonNode.Parse(c.PayloadJson) as JsonObject) ?? "{}"),
        c.Status, Result = c.Type == CommandTypes.Locate && !user.Can(Permissions.Location) ? null : c.Result, c.CreatedBy, c.CreatedAt, c.SentAt, c.CompletedAt, c.AcknowledgedAt
    };

    /// <summary>Resolve a broadcast target to the active devices the user may see. Returns (devices, label, error).</summary>
    public static async Task<(List<Device> devices, string label, string? error)> ResolveBroadcast(MdmDb db, ClaimsPrincipal user, BroadcastRequest req)
    {
        var q = db.Devices.Filter(user).Where(d => d.Status == DeviceStatus.Active);
        switch ((req.TargetType ?? "").ToLowerInvariant())
        {
            case "all":
                return (await q.ToListAsync(), "All devices", null);
            case "group":
                if (string.IsNullOrWhiteSpace(req.TargetValue)) return (new(), "", "Choose a group.");
                return (await q.Where(d => d.Group == req.TargetValue).ToListAsync(), $"Group \"{req.TargetValue}\"", null);
            case "smart":
                if (!int.TryParse(req.TargetValue, out var sgId)) return (new(), "", "Choose a smart group.");
                var sg = await db.SmartGroups.FindAsync(sgId);
                if (sg == null) return (new(), "", "That smart group no longer exists.");
                var violating = await Violating(db);
                var withPolicy = await q.Include(d => d.Policy).ToListAsync();
                var members = withPolicy.Where(d => Services.SmartGroupEval.Matches(sg, d, IsOnline(d), IsCompliant(d, violating))).ToList();
                return (members, $"Smart group \"{sg.Name}\"", null);
            default:
                return (new(), "", "Unknown target.");
        }
    }

    /// <summary>Compile a full support snapshot of one device from everything already in the database.</summary>
    public static async Task<object> BuildDiagnostics(MdmDb db, Device d, ClaimsPrincipal user)
    {
        // Sections the user may not see elsewhere are left out here too.
        bool location = user.Can(Permissions.Location), activity = user.Can(Permissions.Activity);
        var violating = await Violating(db);
        var ruleNames = await db.ComplianceRules.ToDictionaryAsync(r => r.Id, r => r.Name);
        var fenceNames = await db.Geofences.ToDictionaryAsync(f => f.Id, f => f.Name);

        var commands = (await db.Commands.Where(c => c.DeviceId == d.Id).OrderByDescending(c => c.Id).Take(50).ToListAsync()).Select(c => ToDto(c, user));
        var violations = (await db.Violations.Where(v => v.DeviceId == d.Id).OrderByDescending(v => v.DetectedAt).Take(50).ToListAsync())
            .Select(v => new { v.Id, Rule = ruleNames.GetValueOrDefault(v.RuleId, "(deleted rule)"), v.Details, v.DetectedAt, v.ActionTakenAt, v.ResolvedAt, Open = v.ResolvedAt == null });
        var alerts = await db.Alerts.Where(a => a.DeviceId == d.Id).OrderByDescending(a => a.Id).Take(50)
            .Select(a => new { a.Id, a.At, a.Severity, a.Title, a.Details, a.Acknowledged }).ToListAsync();
        var geofenceEvents = (await db.GeofenceEvents.Where(e => e.DeviceId == d.Id).OrderByDescending(e => e.Id).Take(50).ToListAsync())
            .Select(e => new { e.Id, e.At, e.Type, Geofence = fenceNames.GetValueOrDefault(e.GeofenceId, "(deleted)"), e.Latitude, e.Longitude });
        var battery = await db.BatterySamples.Where(s => s.DeviceId == d.Id).OrderByDescending(s => s.At).Take(100)
            .Select(s => new { s.At, s.Level, s.Charging, s.TemperatureC, s.VoltageMv, s.Health }).ToListAsync();
        var appEvents = await db.AppEvents.Where(e => e.DeviceId == d.Id).OrderByDescending(e => e.Id).Take(100).ToListAsync();
        var locations = await db.Locations.Where(l => l.DeviceId == d.Id).OrderByDescending(l => l.At).Take(100)
            .Select(l => new { l.At, l.Latitude, l.Longitude, l.Accuracy }).ToListAsync();

        var since = DateTime.UtcNow.Date.AddDays(-6).ToString("yyyy-MM-dd");
        var usageRows = await db.AppUsage.Where(u => u.DeviceId == d.Id && string.Compare(u.Day, since) >= 0).ToListAsync();
        var usage = usageRows.GroupBy(r => r.PackageName)
            .Select(grp => new { packageName = grp.Key, label = grp.Select(x => x.Label).FirstOrDefault(l => !string.IsNullOrEmpty(l)) ?? grp.Key, seconds = grp.Sum(x => x.ForegroundSeconds) })
            .Where(a => a.seconds > 0).OrderByDescending(a => a.seconds).Take(25).ToList();

        return new
        {
            product = "WebApp MDM",
            generatedAt = DateTime.UtcNow,
            generatedBy = user.UserName(),
            device = ToDetail(d, violating, user),
            policy = d.Policy == null || !user.Can(Permissions.Policies) ? null : new
            {
                d.Policy.Name, d.Policy.Version, AppliedVersion = d.AppliedPolicyVersion, d.PolicyError,
                Applied = PolicyApplied(d), Settings = JsonNode.Parse(d.Policy.SettingsJson)
            },
            commands, violations = user.Can(Permissions.Compliance) ? violations : null, alerts = user.Can(Permissions.Alerts) ? alerts : null,
            geofenceEvents = location ? geofenceEvents : null, battery, appEvents = activity ? appEvents : null, locations = location ? locations : null,
            usageLast7Days = activity ? usage : null
        };
    }

    /// <summary>Removes everything recorded about one device. The audit log keeps its own entries.</summary>
    static async Task DeleteHistory(MdmDb db, Guid id)
    {
        await db.Commands.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.Violations.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.Locations.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.AppUsage.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.DataUsage.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.HelpRequests.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.BatterySamples.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.AppEvents.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.GeofenceEvents.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
        await db.Alerts.Where(x => x.DeviceId == id).ExecuteDeleteAsync();
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapGet("/app-events", async (MdmDb db, ClaimsPrincipal user, string? type, string? search) =>
        {
            var ids = await db.Devices.Filter(user).ToDictionaryAsync(d => d.Id, d => d.Name);
            var q = db.AppEvents.Where(e => ids.Keys.Contains(e.DeviceId));
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(e => e.Type == type);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var t = search.Trim().ToLower();
                q = q.Where(e => e.PackageName.ToLower().Contains(t) || (e.Label ?? "").ToLower().Contains(t));
            }
            var list = await q.OrderByDescending(e => e.Id).Take(300).ToListAsync();
            return list.Select(e => new { e.Id, e.DeviceId, DeviceName = ids.GetValueOrDefault(e.DeviceId), e.Type, e.PackageName, e.Label, e.VersionName, e.System, e.At });
        }).RequireAuthorization(Permissions.Activity);

        g.MapGet("/dashboard/summary", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var devices = await db.Devices.Filter(user).Include(d => d.Policy).Where(d => d.Status == DeviceStatus.Active).ToListAsync();
            var ids = devices.Select(d => d.Id).ToHashSet();
            var violating = await Violating(db);
            var since = DateTime.UtcNow.AddHours(-24);
            var scoped = Scope.Groups(user) != null;
            return new
            {
                total = devices.Count,
                online = devices.Count(IsOnline),
                offline = devices.Count(d => !IsOnline(d)),
                nonCompliant = devices.Count(d => !IsCompliant(d, violating)),
                lostMode = devices.Count(d => d.LostMode),
                rooted = devices.Count(d => d.IsRooted == true),
                pushEnabled = devices.Count(d => d.FcmToken != null),
                openAlerts = !user.Can(Permissions.Alerts) ? 0 : scoped
                    ? (await db.Alerts.Where(a => !a.Acknowledged && a.DeviceId != null).Select(a => a.DeviceId!.Value).ToListAsync()).Count(ids.Contains)
                    : await db.Alerts.CountAsync(a => !a.Acknowledged),
                lowBattery = devices.Count(d => d.BatteryLevel is < 20 && d.Charging != true),
                lowStorage = devices.Count(d => d.StorageTotal > 0 && d.StorageFree * 10 < d.StorageTotal),
                kiosk = devices.Count(d => !string.IsNullOrEmpty(d.KioskPackage)),
                pendingCommands = (await db.Commands.Where(c => c.Status == CommandStatus.Pending || c.Status == CommandStatus.Sent).Select(c => c.DeviceId).ToListAsync()).Count(ids.Contains),
                enrolledLast24h = devices.Count(d => d.EnrolledAt > since),
                byAndroidVersion = devices.GroupBy(d => d.AndroidVersion ?? "Unknown")
                    .Select(x => new { version = x.Key, count = x.Count() }).OrderByDescending(x => x.count),
                byModel = devices.GroupBy(d => $"{d.Manufacturer} {d.Model}".Trim())
                    .Select(x => new { model = x.Key == "" ? "Unknown" : x.Key, count = x.Count() })
                    .OrderByDescending(x => x.count).Take(8),
                recentActivity = scoped || !user.Can(Permissions.AuditLog) ? new List<AuditEntry>() : await db.Audit.OrderByDescending(a => a.Id).Take(10).ToListAsync(),
                recentAlerts = !user.Can(Permissions.Alerts) ? [] : (await db.Alerts.OrderByDescending(a => a.Id).Take(50).ToListAsync())
                    .Where(a => !scoped || (a.DeviceId != null && ids.Contains(a.DeviceId.Value))).Take(8).ToList()
            };
        });

        // The charts on the overview. Days are counted in the viewer's own time zone (minutes ahead of UTC).
        g.MapGet("/dashboard/trends", async (MdmDb db, ClaimsPrincipal user, int? offset) =>
        {
            const int span = 14;
            var shift = TimeSpan.FromMinutes(Math.Clamp(offset ?? 0, -720, 840));
            var today = (DateTime.UtcNow + shift).Date;
            var from = DateTime.SpecifyKind(today.AddDays(1 - span) - shift, DateTimeKind.Utc);
            var devices = await db.Devices.Filter(user).Include(d => d.Policy).Where(d => d.Status == DeviceStatus.Active).ToListAsync();
            var ids = devices.Select(d => d.Id).ToHashSet();
            var scoped = Scope.Groups(user) != null;
            var alerts = !user.Can(Permissions.Alerts) ? []
                : (await db.Alerts.Where(a => a.At >= from).Select(a => new { a.At, a.Severity, a.DeviceId }).ToListAsync())
                    .Where(a => !scoped || (a.DeviceId != null && ids.Contains(a.DeviceId.Value))).ToList();
            var commands = (await db.Commands.Where(c => c.CreatedAt >= from).Select(c => new { c.CreatedAt, c.Status, c.DeviceId }).ToListAsync())
                .Where(c => ids.Contains(c.DeviceId)).ToList();
            var alertDays = alerts.ToLookup(a => (a.At + shift).Date);
            var commandDays = commands.ToLookup(c => (c.CreatedAt + shift).Date);

            // Each step counts only phones that passed the one before, so the numbers can only go down.
            var violating = await Violating(db);
            var dayAgo = DateTime.UtcNow.AddHours(-24);
            var seen = devices.Where(d => d.LastSeenAt > dayAgo).ToList();
            var current = seen.Where(d => d.Policy == null || d.AppliedPolicyVersion == d.Policy.Version).ToList();
            var compliant = current.Where(d => IsCompliant(d, violating)).ToList();
            var clear = compliant.Count(d => !d.LostMode && d.IsRooted != true && !(d.BatteryLevel is < 20 && d.Charging != true) && !(d.StorageTotal > 0 && d.StorageFree * 10 < d.StorageTotal));
            return new
            {
                flow = new { managed = devices.Count, seen = seen.Count, policy = current.Count, compliant = compliant.Count, clear },
                days = Enumerable.Range(0, span).Select(i => today.AddDays(1 - span + i)).Select(day => new
                {
                    day = day.ToString("yyyy-MM-dd"),
                    critical = alertDays[day].Count(a => a.Severity == "critical"),
                    warning = alertDays[day].Count(a => a.Severity == "warning"),
                    info = alertDays[day].Count(a => a.Severity is not ("critical" or "warning")),
                    done = commandDays[day].Count(c => c.Status == CommandStatus.Succeeded),
                    waiting = commandDays[day].Count(c => c.Status is CommandStatus.Pending or CommandStatus.Sent),
                    failed = commandDays[day].Count(c => c.Status is CommandStatus.Failed)
                })
            };
        });

        g.MapGet("/devices", async (MdmDb db, ClaimsPrincipal user, string? search, string? status, string? group, string? tag) =>
        {
            var q = db.Devices.Filter(user).Include(d => d.Policy).AsQueryable();
            q = status == "retired"
                ? q.Where(d => d.Status != DeviceStatus.Active)
                : q.Where(d => d.Status == DeviceStatus.Active);
            if (!string.IsNullOrWhiteSpace(group)) q = q.Where(d => d.Group == group);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLower();
                q = q.Where(d => d.Name.ToLower().Contains(s) || (d.Serial ?? "").ToLower().Contains(s) ||
                                 (d.Imei ?? "").Contains(s) || (d.Model ?? "").ToLower().Contains(s) ||
                                 (d.Group ?? "").ToLower().Contains(s) ||
                                 (d.OwnerName ?? "").ToLower().Contains(s) || (d.OwnerEmail ?? "").ToLower().Contains(s) ||
                                 (d.Tags ?? "").ToLower().Contains(s));
            }
            var list = await q.OrderBy(d => d.Name).ToListAsync();
            if (!string.IsNullOrWhiteSpace(tag))
                list = list.Where(d => SplitTags(d.Tags).Any(t => string.Equals(t, tag.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
            var violating = await Violating(db);
            if (status == "online") list = list.Where(IsOnline).ToList();
            if (status == "offline") list = list.Where(d => !IsOnline(d)).ToList();
            if (status == "noncompliant") list = list.Where(d => !IsCompliant(d, violating)).ToList();
            if (status == "lost") list = list.Where(d => d.LostMode).ToList();
            return list.Select(d => ToSummary(d, violating, user));
        });

        g.MapGet("/devices/groups", async (MdmDb db, ClaimsPrincipal user) =>
            await db.Devices.Filter(user).Where(d => d.Group != null && d.Group != "").Select(d => d.Group!).Distinct().OrderBy(x => x).ToListAsync());

        g.MapGet("/devices/tags", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var raw = await db.Devices.Filter(user).Where(d => d.Tags != null && d.Tags != "").Select(d => d.Tags!).ToListAsync();
            return raw.SelectMany(SplitTags).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase);
        });

        g.MapGet("/devices/map", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var devices = await db.Devices.Filter(user)
                .Where(d => d.Status == DeviceStatus.Active && d.Latitude != null && d.Longitude != null)
                .ToListAsync();
            var violating = await Violating(db);
            return devices.Select(d => new
            {
                d.Id, d.Name, d.Group, d.Model, d.Manufacturer,
                lat = d.Latitude, lng = d.Longitude, d.LocationAt,
                online = IsOnline(d), compliant = IsCompliant(d, violating),
                lost = d.LostMode, battery = d.BatteryLevel
            });
        }).RequireAuthorization(Permissions.Location);

        g.MapGet("/devices/{id:guid}", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.Include(x => x.Policy).FirstOrDefaultAsync(x => x.Id == id);
            return !user.CanAccess(d) ? Results.NotFound() : Results.Ok(ToDetail(d!, await Violating(db), user));
        });

        g.MapGet("/devices/{id:guid}/violations", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var rules = await db.ComplianceRules.ToDictionaryAsync(r => r.Id, r => r.Name);
            var list = await db.Violations.Where(v => v.DeviceId == id).OrderByDescending(v => v.Id).Take(50).ToListAsync();
            return Results.Ok(list.Select(v => new { v.Id, v.RuleId, RuleName = rules.GetValueOrDefault(v.RuleId, "(deleted rule)"), v.Details, v.DetectedAt, v.ActionTakenAt, v.ResolvedAt }));
        }).RequireAuthorization(Permissions.Compliance);

        // The current SIM becomes the expected one (e.g. after a legitimate SIM replacement).
        g.MapPost("/devices/{id:guid}/accept-sim", async (Guid id, MdmDb db, Audit audit, ComplianceEngine compliance, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            d!.SimBaseline = d.SimFingerprint;
            audit.Log("device.sim_accepted", d.Name, d.SimInfo);
            await compliance.Evaluate(d);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.DevicesEdit);

        g.MapPatch("/devices/{id:guid}", async (Guid id, UpdateDeviceRequest req, MdmDb db, Audit audit, ClaimsPrincipal user, LiveHub live) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            d = d!;
            var movesPolicy = req.ClearPolicy ? d.PolicyId != null : req.PolicyId.HasValue && req.PolicyId != d.PolicyId;
            if (movesPolicy && !user.Can(Permissions.PoliciesAssign))
                return Results.Json(new { error = "You are not allowed to change a device's policy." }, statusCode: 403);
            if (!user.Can(Permissions.DevicesEdit) && (req.Name ?? req.Group ?? req.Notes ?? req.Tags ?? req.OwnerName ?? req.OwnerEmail ?? req.AssetTag ?? req.PurchaseDate ?? req.PurchasePrice ?? req.WarrantyUntil ?? req.IssueCondition) != null)
                return Results.Json(new { error = "You are not allowed to edit devices." }, statusCode: 403);
            if (req.Group != null && !user.CanSeeGroup(req.Group.Trim() == "" ? null : req.Group.Trim()))
                return Results.BadRequest(new { error = "You can only move devices into your own groups." });
            if (req.Name != null) d.Name = req.Name.Trim();
            if (req.Group != null) d.Group = req.Group.Trim() == "" ? null : req.Group.Trim();
            if (req.Notes != null) d.Notes = req.Notes;
            if (req.Tags != null)
                d.Tags = NormalizeTags(req.Tags);
            var owner = (d.OwnerName, d.OwnerEmail);
            if (req.OwnerName != null) d.OwnerName = req.OwnerName.Trim() == "" ? null : req.OwnerName.Trim();
            if (req.OwnerEmail != null) d.OwnerEmail = req.OwnerEmail.Trim() == "" ? null : req.OwnerEmail.Trim();
            if (req.AssetTag != null) d.AssetTag = req.AssetTag.Trim() == "" ? null : req.AssetTag.Trim();
            if (req.PurchasePrice != null) d.PurchasePrice = req.PurchasePrice.Trim() == "" ? null : req.PurchasePrice.Trim();
            if (req.IssueCondition != null) d.IssueCondition = req.IssueCondition.Trim() == "" ? null : req.IssueCondition.Trim();
            if (req.PurchaseDate != null) d.PurchaseDate = ParseDate(req.PurchaseDate);
            if (req.WarrantyUntil != null) d.WarrantyUntil = ParseDate(req.WarrantyUntil);
            if (req.ClearPolicy) d.PolicyId = null;
            else if (req.PolicyId.HasValue)
            {
                if (await db.Policies.FindAsync(req.PolicyId.Value) == null) return Results.BadRequest(new { error = "Unknown policy." });
                d.PolicyId = req.PolicyId;
            }
            var codeRevoked = owner != (d.OwnerName, d.OwnerEmail) && PortalApi.Revoke(d, audit, "owner changed");
            audit.Log("device.updated", d.Name, JsonSerializer.Serialize(req));
            await db.SaveChangesAsync();
            live.Publish("device", new { id = d.Id }, d.Group);
            return Results.Ok(new { codeRevoked });
        });

        // Removes the record only. Use the RETIRE or WIPE command to act on the phone itself.
        g.MapDelete("/devices/{id:guid}", async (Guid id, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            d = d!;
            await DeleteHistory(db, id);
            db.Devices.Remove(d);
            audit.Log("device.deleted", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.DevicesDelete);

        // Seed a realistic sample ("demo") device so the console can be shown populated
        // before any real phone is enrolled. Demo devices carry an IsDemo flag, are clearly
        // badged, and are always deletable.
        g.MapPost("/devices/demo", async (MdmDb db, Audit audit, LiveHub live, ClaimsPrincipal user) =>
        {
            var (d, locations) = BuildDemoDevice();
            db.Devices.Add(d);
            db.Locations.AddRange(locations);
            audit.Log("device.demo_created", d.Name);
            await db.SaveChangesAsync();
            live.Publish("device", new { id = d.Id }, d.Group);
            return Results.Ok(ToSummary(d, await Violating(db), user));
        }).RequireAuthorization(Roles.Admin);

        // Remove every demo device in one go (cleanup after a demo).
        g.MapDelete("/devices/demo", async (MdmDb db, Audit audit) =>
        {
            var ids = await db.Devices.Where(d => d.IsDemo).Select(d => d.Id).ToListAsync();
            foreach (var id in ids)
            {
                await DeleteHistory(db, id);
            }
            await db.Devices.Where(d => d.IsDemo).ExecuteDeleteAsync();
            audit.Log("device.demo_cleared", null, $"{ids.Count} removed");
            return Results.Ok(new { removed = ids.Count });
        }).RequireAuthorization(Roles.Admin);

        g.MapGet("/devices/{id:guid}/commands", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
            !user.CanAccess(await db.Devices.FindAsync(id)) ? Results.NotFound() : Results.Ok((await db.Commands.Where(c => c.DeviceId == id).OrderByDescending(c => c.Id).Take(100).ToListAsync()).Select(c => ToDto(c, user))));

        g.MapGet("/devices/{id:guid}/app-events", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            return Results.Ok(await db.AppEvents.Where(e => e.DeviceId == id).OrderByDescending(e => e.Id).Take(300).ToListAsync());
        }).RequireAuthorization(Permissions.Activity);

        g.MapGet("/devices/{id:guid}/locations", async (Guid id, MdmDb db, ClaimsPrincipal user, int? hours) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var since = DateTime.UtcNow.AddHours(-Math.Clamp(hours ?? 24, 1, 24 * 3650));
            return Results.Ok(await db.Locations.Where(l => l.DeviceId == id && l.At > since).OrderByDescending(l => l.At).Take(1000).ToListAsync());
        }).RequireAuthorization(Permissions.Location);

        // Latest live screen frame for the remote-view page. Returns 204 while no frame is arriving
        // (session not started, or the phone user hasn't consented / has revoked the capture).
        g.MapGet("/devices/{id:guid}/screen", async (Guid id, MdmDb db, ClaimsPrincipal user, ScreenStream screen) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var frame = screen.Get(id);
            return frame == null ? Results.NoContent() : Results.File(frame.Jpeg, "image/jpeg");
        }).RequireAuthorization(Permissions.CmdScreen);

        // Battery history for the health/charge trend chart.
        g.MapGet("/devices/{id:guid}/battery", async (Guid id, MdmDb db, ClaimsPrincipal user, int? hours) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var since = DateTime.UtcNow.AddHours(-Math.Clamp(hours ?? 48, 1, 720));
            var rows = await db.BatterySamples.Where(s => s.DeviceId == id && s.At > since)
                .OrderBy(s => s.At).Take(2000)
                .Select(s => new { s.At, s.Level, s.Charging, s.TemperatureC, s.VoltageMv, s.Health }).ToListAsync();
            return Results.Ok(rows);
        });

        // Aggregate app-usage (foreground time) for a device over the last N days. No message content — just time per app.
        g.MapGet("/devices/{id:guid}/usage", async (Guid id, MdmDb db, ClaimsPrincipal user, int? days) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var n = Math.Clamp(days ?? 7, 1, 90);
            var from = DateTime.UtcNow.Date.AddDays(-(n - 1)).ToString("yyyy-MM-dd");
            var rows = await db.AppUsage.Where(u => u.DeviceId == id && string.Compare(u.Day, from) >= 0).ToListAsync();
            var apps = rows.GroupBy(r => r.PackageName)
                .Select(grp => new
                {
                    packageName = grp.Key,
                    label = grp.Select(x => x.Label).FirstOrDefault(l => !string.IsNullOrEmpty(l)) ?? grp.Key,
                    seconds = grp.Sum(x => x.ForegroundSeconds),
                    lastUsedAt = grp.Max(x => x.LastUsedAt)
                })
                .Where(a => a.seconds > 0).OrderByDescending(a => a.seconds).Take(40).ToList();
            var perDay = rows.GroupBy(r => r.Day).Select(grp => new { day = grp.Key, seconds = grp.Sum(x => x.ForegroundSeconds) })
                .OrderBy(x => x.day).ToList();
            return Results.Ok(new { days = n, totalSeconds = apps.Sum(a => a.seconds), apps, perDay });
        }).RequireAuthorization(Permissions.Activity);

        // Feature 3: daily mobile vs Wi-Fi data totals for a device over the last N days.
        g.MapGet("/devices/{id:guid}/data-usage", async (Guid id, MdmDb db, ClaimsPrincipal user, int? days) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var n = Math.Clamp(days ?? 14, 1, 90);
            var from = DateTime.UtcNow.Date.AddDays(-(n - 1)).ToString("yyyy-MM-dd");
            var rows = await db.DataUsage.Where(u => u.DeviceId == id && string.Compare(u.Day, from) >= 0)
                .OrderBy(u => u.Day)
                .Select(u => new { day = u.Day, mobileBytes = u.MobileBytes, wifiBytes = u.WifiBytes }).ToListAsync();
            return Results.Ok(new { days = n, mobileBytes = rows.Sum(r => r.mobileBytes), wifiBytes = rows.Sum(r => r.wifiBytes), perDay = rows });
        }).RequireAuthorization(Permissions.Activity);

        // Remote diagnostics bundle: everything the server knows about one device, compiled into
        // a single JSON snapshot for support/troubleshooting. No message content — managed data only.
        g.MapGet("/devices/{id:guid}/diagnostics", async (Guid id, MdmDb db, ClaimsPrincipal user, Audit audit) =>
        {
            var d = await db.Devices.Include(x => x.Policy).FirstOrDefaultAsync(x => x.Id == id);
            if (!user.CanAccess(d)) return Results.NotFound();
            var bundle = await BuildDiagnostics(db, d!, user);
            audit.Log("device.diagnostics", d!.Name);
            await db.SaveChangesAsync();
            return Results.Ok(bundle);
        });

        // Same bundle, as a downloadable .json file.
        g.MapGet("/devices/{id:guid}/diagnostics.json", async (Guid id, MdmDb db, ClaimsPrincipal user, Audit audit) =>
        {
            var d = await db.Devices.Include(x => x.Policy).FirstOrDefaultAsync(x => x.Id == id);
            if (!user.CanAccess(d)) return Results.NotFound();
            var bundle = await BuildDiagnostics(db, d!, user);
            audit.Log("device.diagnostics", d!.Name, "download");
            await db.SaveChangesAsync();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(bundle, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            var safe = new string((d!.Name ?? "device").Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray());
            return Results.File(bytes, "application/json", $"diagnostics-{safe}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json");
        });

        g.MapPost("/devices/{id:guid}/commands", async (Guid id, CommandRequest req, MdmDb db, Audit audit, ClaimsPrincipal user, Firebase fcm, LiveHub live) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            if (!user.MaySend(req.Type ?? "")) return Results.Json(new { error = "You are not allowed to send that command." }, statusCode: 403);
            if (Approvals.Needs(req.Type ?? "") && await Approvals.Enabled(db))
            {
                var pa = Approvals.QueueCommand(db, d!, req.Type!, req.Payload, req.Reason, user.UserName());
                audit.Log("approval.requested", d!.Name, req.Type);
                await db.SaveChangesAsync();
                live.Publish("approval", new { id = pa.Id }, null);
                return Results.Ok(new { pending = true, approvalId = pa.Id });
            }
            var (cmd, error) = await CreateCommand(db, d!, req.Type!, req.Payload, user.UserName());
            if (error != null) return Results.BadRequest(new { error });
            audit.Log($"command.{req.Type!.ToLowerInvariant()}", d!.Name, Redact(req.Payload));
            await db.SaveChangesAsync();
            fcm.WakeInBackground(new[] { d.FcmToken });
            live.Publish("command", new { deviceId = d.Id }, d.Group);
            return Results.Ok(ToDto(cmd!, user));
        });

        g.MapPost("/commands/bulk", async (BulkCommandRequest req, MdmDb db, Audit audit, ClaimsPrincipal user, Firebase fcm, LiveHub live) =>
        {
            if (req.Type == null || req.DeviceIds == null) return Results.BadRequest(new { error = "Pick a command and at least one device." });
            if (CommandTypes.Destructive.Contains(req.Type))
                return Results.BadRequest(new { error = "Wipe and retire must be sent one device at a time." });
            if (!user.MaySend(req.Type)) return Results.Json(new { error = "You are not allowed to send that command." }, statusCode: 403);
            var devices = await db.Devices.Filter(user).Where(d => req.DeviceIds.Contains(d.Id)).ToListAsync();
            foreach (var d in devices)
            {
                var (_, error) = await CreateCommand(db, d, req.Type, req.Payload, user.UserName());
                if (error != null) return Results.BadRequest(new { error });
            }
            audit.Log($"command.bulk.{req.Type.ToLowerInvariant()}", $"{devices.Count} devices", Redact(req.Payload));
            await db.SaveChangesAsync();
            fcm.WakeInBackground(devices.Select(d => d.FcmToken));
            foreach (var d in devices) live.Publish("command", new { deviceId = d.Id }, d.Group);
            return Results.Ok(new { queued = devices.Count });
        }).RequireAuthorization(Permissions.Broadcast);

        // Broadcast a command to every device in a target (all / a static group / a smart group),
        // resolved server-side so the browser never sends device lists and scope/role are enforced here.
        g.MapPost("/commands/broadcast/preview", async (BroadcastRequest req, MdmDb db, ClaimsPrincipal user) =>
        {
            var (devices, _, error) = await ResolveBroadcast(db, user, req);
            return error != null ? Results.BadRequest(new { error }) : Results.Ok(new { count = devices.Count });
        }).RequireAuthorization(Permissions.Broadcast);

        g.MapPost("/commands/broadcast", async (BroadcastRequest req, MdmDb db, Audit audit, ClaimsPrincipal user, Firebase fcm, LiveHub live) =>
        {
            if (CommandTypes.Destructive.Contains((req.Type ?? "").ToUpperInvariant()))
                return Results.BadRequest(new { error = "Wipe and retire cannot be broadcast — send them one device at a time." });
            if (!user.MaySend(req.Type ?? "")) return Results.Json(new { error = "You are not allowed to send that command." }, statusCode: 403);
            var (devices, label, error) = await ResolveBroadcast(db, user, req);
            if (error != null) return Results.BadRequest(new { error });
            if (devices.Count == 0) return Results.BadRequest(new { error = "No active devices match that target." });
            if (await Approvals.Enabled(db))
            {
                var pa = Approvals.QueueBroadcast(db, req, $"{label}: {devices.Count} device{(devices.Count == 1 ? "" : "s")}", req.Reason, user.UserName());
                audit.Log("approval.requested", $"broadcast {label}", req.Type);
                await db.SaveChangesAsync();
                live.Publish("approval", new { id = pa.Id }, null);
                return Results.Ok(new { pending = true, approvalId = pa.Id, target = label });
            }
            foreach (var d in devices)
            {
                var (_, cmdErr) = await CreateCommand(db, d, req.Type!, req.Payload, user.UserName());
                if (cmdErr != null) return Results.BadRequest(new { error = cmdErr });
            }
            audit.Log($"command.broadcast.{req.Type!.ToLowerInvariant()}", $"{label}: {devices.Count} devices", Redact(req.Payload));
            await db.SaveChangesAsync();
            fcm.WakeInBackground(devices.Select(d => d.FcmToken));
            foreach (var d in devices) live.Publish("command", new { deviceId = d.Id }, d.Group);
            return Results.Ok(new { queued = devices.Count, target = label });
        }).RequireAuthorization(Permissions.Broadcast);

        g.MapPost("/commands/{id:long}/cancel", async (long id, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var c = await db.Commands.FindAsync(id);
            if (c == null || !user.CanAccess(await db.Devices.FindAsync(c.DeviceId))) return Results.NotFound();
            if (!user.MaySend(c.Type)) return Results.Json(new { error = "You are not allowed to cancel that command." }, statusCode: 403);
            if (c.Status != CommandStatus.Pending && c.Status != CommandStatus.Sent)
                return Results.BadRequest(new { error = "Only pending commands can be cancelled." });
            c.Status = CommandStatus.Cancelled;
            c.CompletedAt = DateTime.UtcNow;
            audit.Log("command.cancelled", c.Type, $"command {c.Id}");
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    private static string? Redact(JsonObject? payload)
    {
        if (payload == null) return null;
        var copy = JsonNode.Parse(payload.ToJsonString())!.AsObject();
        if (copy.ContainsKey("password")) copy["password"] = "***";
        return copy.ToJsonString();
    }

    static readonly (string Make, string Model, int Sdk, string Ver)[] DemoModels =
    {
        ("Google", "Pixel 8", 34, "14"), ("Google", "Pixel 7a", 34, "14"),
        ("Samsung", "Galaxy S23", 34, "14"), ("Samsung", "Galaxy A54", 33, "13"),
        ("OnePlus", "11R", 33, "13"), ("Xiaomi", "Redmi Note 13", 33, "13"),
        ("Motorola", "Edge 40", 33, "13"), ("Nothing", "Phone (2)", 34, "14"),
    };
    static readonly (string Name, double Lat, double Lng)[] DemoPlaces =
    {
        ("Pune", 18.5204, 73.8567), ("Mumbai", 19.0760, 72.8777), ("Bengaluru", 12.9716, 77.5946),
        ("Delhi", 28.6139, 77.2090), ("Hyderabad", 17.3850, 78.4867), ("Chennai", 13.0827, 80.2707),
    };
    static readonly string[] DemoFirstNames = { "Aarav", "Diya", "Vihaan", "Ananya", "Kabir", "Isha", "Arjun", "Meera", "Rohan", "Priya" };
    static readonly (string Label, string Pkg, string Ver)[] DemoApps =
    {
        ("Chrome", "com.android.chrome", "120.0"), ("Gmail", "com.google.android.gm", "2023.12"),
        ("WhatsApp", "com.whatsapp", "2.23.25"), ("Maps", "com.google.android.apps.maps", "11.108"),
        ("Slack", "com.Slack", "23.11"), ("Zoom", "us.zoom.videomeetings", "5.16"),
        ("Teams", "com.microsoft.teams", "1416"), ("Drive", "com.google.android.apps.docs", "2.23"),
    };

    /// <summary>Builds a realistic sample device (and a short location trail) for demos.</summary>
    static (Device, List<LocationPoint>) BuildDemoDevice()
    {
        var r = Random.Shared;
        var (make, model, sdk, ver) = DemoModels[r.Next(DemoModels.Length)];
        var place = DemoPlaces[r.Next(DemoPlaces.Length)];
        var owner = DemoFirstNames[r.Next(DemoFirstNames.Length)];
        var now = DateTime.UtcNow;
        var battery = r.Next(18, 100);
        var rooted = r.Next(0, 8) == 0;                 // ~1 in 8 flagged, for an interesting dashboard
        var storageTotal = (long)(r.Next(64, 257)) * 1_000_000_000L;
        var apps = DemoApps.OrderBy(_ => r.Next()).Take(r.Next(4, DemoApps.Length))
            .Select(a => new JsonObject { ["packageName"] = a.Pkg, ["label"] = a.Label, ["versionName"] = a.Ver, ["versionCode"] = r.Next(100, 9999), ["system"] = false, ["hidden"] = false });
        var apps2 = new JsonArray(apps.ToArray<JsonNode?>());

        var d = new Device
        {
            Name = $"{owner}'s {model}",
            IsDemo = true,
            Status = DeviceStatus.Active,
            TokenHash = "demo-" + Guid.NewGuid().ToString("N"),
            Group = new[] { "Sales", "Field", "Support", "Operations" }[r.Next(4)],
            OwnerName = owner,
            OwnerEmail = owner.ToLowerInvariant() + "@primefixel.com",
            Tags = string.Join(",", new[] { "company-owned", "loaner", "VIP", "warehouse", "field-kit" }.OrderBy(_ => r.Next()).Take(r.Next(1, 3))),
            Manufacturer = make, Model = model, SdkInt = sdk, AndroidVersion = ver,
            Serial = "DEMO" + r.Next(100000, 999999), Imei = r.NextInt64(350000000000000, 359999999999999).ToString(),
            SecurityPatch = now.AddDays(-r.Next(5, 60)).ToString("yyyy-MM-01"),
            AgentVersion = "1.0.0", ManagementMode = "Device Owner",
            BatteryLevel = battery, Charging = r.Next(0, 2) == 1,
            BatteryTemperatureC = Math.Round(26 + r.NextDouble() * 10, 1), BatteryVoltageMv = r.Next(3700, 4350),
            BatteryHealth = "GOOD",
            StorageTotal = storageTotal, StorageFree = (long)(storageTotal * (0.2 + r.NextDouble() * 0.6)),
            RamTotal = (long)(new[] { 6, 8, 12 }[r.Next(3)]) * 1_000_000_000L,
            WifiSsid = new[] { "PrimeFixel-Office", "PrimeFixel-Guest", "4G LTE" }[r.Next(3)],
            IpAddress = $"10.0.{r.Next(0, 255)}.{r.Next(2, 254)}", NetworkType = r.Next(0, 2) == 0 ? "WIFI" : "MOBILE",
            IsDeviceSecure = true, IsEncrypted = true,
            IsRooted = rooted, RootReason = rooted ? "su binary present (demo)" : null,
            SimInfo = "Jio" + (r.Next(0, 2) == 0 ? "" : " / Airtel"),
            Latitude = place.Lat, Longitude = place.Lng, LocationAccuracy = r.Next(8, 40), LocationAt = now.AddMinutes(-r.Next(0, 20)),
            InstalledAppsJson = apps2.ToJsonString(),
            CheckInIntervalSeconds = 60,
            EnrolledAt = now.AddDays(-r.Next(1, 120)),
            LastSeenAt = now.AddSeconds(-r.Next(0, 90)),   // looks online right after creation
        };

        // a small recent location trail around the chosen place
        var locs = new List<LocationPoint>();
        for (var i = 5; i >= 0; i--)
            locs.Add(new LocationPoint
            {
                DeviceId = d.Id,
                Latitude = place.Lat + (r.NextDouble() - 0.5) * 0.02,
                Longitude = place.Lng + (r.NextDouble() - 0.5) * 0.02,
                Accuracy = r.Next(8, 40),
                At = now.AddMinutes(-i * 12)
            });
        return (d, locs);
    }

    public static async Task<(Command?, string?)> CreateCommand(MdmDb db, Device d, string type, JsonObject? payload, string actor)
    {
        type = (type ?? "").ToUpperInvariant();
        if (!CommandTypes.All.Contains(type)) return (null, $"Unknown command '{type}'.");
        if (d.Status != DeviceStatus.Active) return (null, "Device is not active.");
        payload ??= new JsonObject();

        string? Str(string key) => payload.TryGetPropertyValue(key, out var v) ? v?.GetValue<string>() : null;

        switch (type)
        {
            case CommandTypes.ResetPassword:
                var pw = Str("password") ?? "";
                if (pw.Length is > 0 and < 4) return (null, "Password must be at least 4 characters, or empty to remove it.");
                break;
            case CommandTypes.Message:
                if (string.IsNullOrWhiteSpace(Str("text"))) return (null, "Message text is required.");
                break;
            case CommandTypes.LostModeOn:
                if (string.IsNullOrWhiteSpace(Str("message"))) payload["message"] = "This device has been reported lost. Please return it to its owner.";
                break;
            case CommandTypes.InstallApp:
                var appId = payload.TryGetPropertyValue("appId", out var a) ? a?.GetValue<int>() : null;
                if (appId == null || await db.Apps.FindAsync(appId.Value) == null) return (null, "Pick an app from the catalog.");
                break;
            case CommandTypes.PushFile:
                var fileId = payload.TryGetPropertyValue("fileId", out var fv) ? fv?.GetValue<int>() : null;
                if (fileId == null || await db.Files.FindAsync(fileId.Value) == null) return (null, "Pick a file from the content library.");
                break;
            case CommandTypes.UninstallApp:
            case CommandTypes.HideApp:
            case CommandTypes.UnhideApp:
            case CommandTypes.ClearAppData:
            case CommandTypes.KioskOn:
                if (string.IsNullOrWhiteSpace(Str("packageName"))) return (null, "Package name is required.");
                if (Str("packageName") == AgentInfo.PackageName && type != CommandTypes.ClearAppData)
                    return (null, "That is the MDM agent itself.");
                break;
        }

        var cmd = new Command
        {
            DeviceId = d.Id,
            Type = type,
            PayloadJson = payload.Count == 0 ? null : payload.ToJsonString(),
            CreatedBy = actor
        };
        db.Commands.Add(cmd);
        return (cmd, null);
    }
}
