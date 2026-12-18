using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class DevicesApi
{
    public record UpdateDeviceRequest(string? Name, string? Group, string? Notes, int? PolicyId, bool ClearPolicy = false);
    public record CommandRequest(string Type, JsonObject? Payload);
    public record BulkCommandRequest(List<Guid> DeviceIds, string Type, JsonObject? Payload);
    public record BroadcastRequest(string TargetType, string? TargetValue, string? Type, JsonObject? Payload);

    public static bool IsOnline(Device d) =>
        d.LastSeenAt.HasValue &&
        d.LastSeenAt.Value > DateTime.UtcNow.AddSeconds(-Math.Max(180, d.CheckInIntervalSeconds * 3));

    public static bool PolicyApplied(Device d) =>
        d.PolicyError == null && (d.Policy == null || d.AppliedPolicyVersion >= d.Policy.Version);

    /// <summary>Compliant = latest policy applied cleanly and no open compliance-rule violations.</summary>
    public static bool IsCompliant(Device d, ISet<Guid>? violating = null) =>
        PolicyApplied(d) && (violating == null || !violating.Contains(d.Id));

    public static async Task<HashSet<Guid>> Violating(MdmDb db) =>
        (await db.Violations.Where(v => v.ResolvedAt == null).Select(v => v.DeviceId).Distinct().ToListAsync()).ToHashSet();

    public static object ToSummary(Device d, ISet<Guid> violating) => new
    {
        d.Id, d.Name, d.Group, d.Status, d.Manufacturer, d.Model, d.Serial, d.AndroidVersion,
        d.BatteryLevel, d.Charging, d.StorageTotal, d.StorageFree, d.LastSeenAt, d.EnrolledAt,
        d.PolicyId, PolicyName = d.Policy?.Name, d.KioskPackage, d.AgentVersion,
        Online = IsOnline(d), Compliant = IsCompliant(d, violating), d.Latitude, d.Longitude, d.LostMode, d.IsRooted,
        PushEnabled = d.FcmToken != null
    };

    public static object ToDetail(Device d, ISet<Guid> violating) => new
    {
        d.Id, d.Name, d.Group, d.Notes, d.Status, d.Manufacturer, d.Model, d.Serial, d.Imei, d.AndroidVersion,
        d.SdkInt, d.SecurityPatch, d.AgentVersion, d.ManagementMode, d.BatteryLevel, d.Charging,
        d.BatteryTemperatureC, d.BatteryVoltageMv, d.BatteryHealth, d.StorageTotal,
        d.StorageFree, d.RamTotal, d.WifiSsid, d.IpAddress, d.NetworkType, d.IsDeviceSecure, d.IsEncrypted,
        d.Latitude, d.Longitude, d.LocationAccuracy, d.LocationAt, d.KioskPackage, d.PolicyId,
        PolicyName = d.Policy?.Name, PolicyVersion = d.Policy?.Version, d.AppliedPolicyVersion, d.PolicyError,
        d.CheckInIntervalSeconds, d.EnrolledAt, d.LastSeenAt, Online = IsOnline(d), Compliant = IsCompliant(d, violating),
        PolicyApplied = PolicyApplied(d), d.IsRooted, d.RootReason, d.SimInfo, SimChanged = d.SimBaseline != null && d.SimFingerprint != null && d.SimBaseline != d.SimFingerprint,
        d.LostMode, d.LostModeMessage, d.LostModePhone, d.LostModeSince, PushEnabled = d.FcmToken != null, d.FcmTokenAt,
        d.PortalCode,
        InstalledApps = string.IsNullOrEmpty(d.InstalledAppsJson) ? null : JsonNode.Parse(d.InstalledAppsJson)
    };

    public static object ToDto(Command c) => new
    {
        c.Id, c.DeviceId, c.Type,
        Payload = c.PayloadJson == null ? null : JsonNode.Parse(c.PayloadJson),
        c.Status, c.Result, c.CreatedBy, c.CreatedAt, c.SentAt, c.CompletedAt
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
    public static async Task<object> BuildDiagnostics(MdmDb db, Device d, string? by)
    {
        var violating = await Violating(db);
        var ruleNames = await db.ComplianceRules.ToDictionaryAsync(r => r.Id, r => r.Name);
        var fenceNames = await db.Geofences.ToDictionaryAsync(f => f.Id, f => f.Name);

        var commands = (await db.Commands.Where(c => c.DeviceId == d.Id).OrderByDescending(c => c.Id).Take(50).ToListAsync()).Select(ToDto);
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
            generatedBy = by,
            device = ToDetail(d, violating),
            policy = d.Policy == null ? null : new
            {
                d.Policy.Name, d.Policy.Version, AppliedVersion = d.AppliedPolicyVersion, d.PolicyError,
                Applied = PolicyApplied(d), Settings = JsonNode.Parse(d.Policy.SettingsJson)
            },
            commands, violations, alerts, geofenceEvents, battery, appEvents, locations,
            usageLast7Days = usage
        };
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
        });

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
                openAlerts = scoped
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
                recentActivity = scoped ? new List<AuditEntry>() : await db.Audit.OrderByDescending(a => a.Id).Take(10).ToListAsync(),
                recentAlerts = (await db.Alerts.OrderByDescending(a => a.Id).Take(50).ToListAsync())
                    .Where(a => !scoped || (a.DeviceId != null && ids.Contains(a.DeviceId.Value))).Take(8)
            };
        });

        g.MapGet("/devices", async (MdmDb db, ClaimsPrincipal user, string? search, string? status, string? group) =>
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
                                 (d.Group ?? "").ToLower().Contains(s));
            }
            var list = await q.OrderBy(d => d.Name).ToListAsync();
            var violating = await Violating(db);
            if (status == "online") list = list.Where(IsOnline).ToList();
            if (status == "offline") list = list.Where(d => !IsOnline(d)).ToList();
            if (status == "noncompliant") list = list.Where(d => !IsCompliant(d, violating)).ToList();
            if (status == "lost") list = list.Where(d => d.LostMode).ToList();
            return list.Select(d => ToSummary(d, violating));
        });

        g.MapGet("/devices/groups", async (MdmDb db, ClaimsPrincipal user) =>
            await db.Devices.Filter(user).Where(d => d.Group != null && d.Group != "").Select(d => d.Group!).Distinct().OrderBy(x => x).ToListAsync());

        g.MapGet("/devices/{id:guid}", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.Include(x => x.Policy).FirstOrDefaultAsync(x => x.Id == id);
            return !user.CanAccess(d) ? Results.NotFound() : Results.Ok(ToDetail(d!, await Violating(db)));
        });

        g.MapGet("/devices/{id:guid}/violations", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var rules = await db.ComplianceRules.ToDictionaryAsync(r => r.Id, r => r.Name);
            var list = await db.Violations.Where(v => v.DeviceId == id).OrderByDescending(v => v.Id).Take(50).ToListAsync();
            return Results.Ok(list.Select(v => new { v.Id, v.RuleId, RuleName = rules.GetValueOrDefault(v.RuleId, "(deleted rule)"), v.Details, v.DetectedAt, v.ActionTakenAt, v.ResolvedAt }));
        });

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
        }).RequireAuthorization(Roles.Admin);

        g.MapPatch("/devices/{id:guid}", async (Guid id, UpdateDeviceRequest req, MdmDb db, Audit audit, ClaimsPrincipal user, LiveHub live) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            d = d!;
            if (req.Group != null && !user.CanSeeGroup(req.Group.Trim() == "" ? null : req.Group.Trim()))
                return Results.BadRequest(new { error = "You can only move devices into your own groups." });
            if (req.Name != null) d.Name = req.Name.Trim();
            if (req.Group != null) d.Group = req.Group.Trim() == "" ? null : req.Group.Trim();
            if (req.Notes != null) d.Notes = req.Notes;
            if (req.ClearPolicy) d.PolicyId = null;
            else if (req.PolicyId.HasValue)
            {
                if (await db.Policies.FindAsync(req.PolicyId.Value) == null) return Results.BadRequest(new { error = "Unknown policy." });
                d.PolicyId = req.PolicyId;
            }
            audit.Log("device.updated", d.Name, JsonSerializer.Serialize(req));
            await db.SaveChangesAsync();
            live.Publish("device", new { id = d.Id }, d.Group);
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // Removes the record only. Use the RETIRE or WIPE command to act on the phone itself.
        g.MapDelete("/devices/{id:guid}", async (Guid id, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            d = d!;
            await db.Commands.Where(c => c.DeviceId == id).ExecuteDeleteAsync();
            await db.Violations.Where(c => c.DeviceId == id).ExecuteDeleteAsync();
            await db.Locations.Where(c => c.DeviceId == id).ExecuteDeleteAsync();
            await db.AppUsage.Where(c => c.DeviceId == id).ExecuteDeleteAsync();
            await db.BatterySamples.Where(c => c.DeviceId == id).ExecuteDeleteAsync();
            db.Devices.Remove(d);
            audit.Log("device.deleted", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapGet("/devices/{id:guid}/commands", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
            !user.CanAccess(await db.Devices.FindAsync(id)) ? Results.NotFound() : Results.Ok((await db.Commands.Where(c => c.DeviceId == id).OrderByDescending(c => c.Id).Take(100).ToListAsync()).Select(ToDto)));

        g.MapGet("/devices/{id:guid}/app-events", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            return Results.Ok(await db.AppEvents.Where(e => e.DeviceId == id).OrderByDescending(e => e.Id).Take(300).ToListAsync());
        });

        g.MapGet("/devices/{id:guid}/locations", async (Guid id, MdmDb db, ClaimsPrincipal user, int? hours) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var since = DateTime.UtcNow.AddHours(-(hours ?? 24));
            return Results.Ok(await db.Locations.Where(l => l.DeviceId == id && l.At > since).OrderByDescending(l => l.At).Take(1000).ToListAsync());
        });

        // Latest live screen frame for the remote-view page. Returns 204 while no frame is arriving
        // (session not started, or the phone user hasn't consented / has revoked the capture).
        g.MapGet("/devices/{id:guid}/screen", async (Guid id, MdmDb db, ClaimsPrincipal user, ScreenStream screen) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var frame = screen.Get(id);
            return frame == null ? Results.NoContent() : Results.File(frame.Jpeg, "image/jpeg");
        });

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
        });

        // Remote diagnostics bundle: everything the server knows about one device, compiled into
        // a single JSON snapshot for support/troubleshooting. No message content — managed data only.
        g.MapGet("/devices/{id:guid}/diagnostics", async (Guid id, MdmDb db, ClaimsPrincipal user, Audit audit) =>
        {
            var d = await db.Devices.Include(x => x.Policy).FirstOrDefaultAsync(x => x.Id == id);
            if (!user.CanAccess(d)) return Results.NotFound();
            var bundle = await BuildDiagnostics(db, d!, user.UserName());
            audit.Log("device.diagnostics", d!.Name);
            await db.SaveChangesAsync();
            return Results.Ok(bundle);
        });

        // Same bundle, as a downloadable .json file.
        g.MapGet("/devices/{id:guid}/diagnostics.json", async (Guid id, MdmDb db, ClaimsPrincipal user, Audit audit) =>
        {
            var d = await db.Devices.Include(x => x.Policy).FirstOrDefaultAsync(x => x.Id == id);
            if (!user.CanAccess(d)) return Results.NotFound();
            var bundle = await BuildDiagnostics(db, d!, user.UserName());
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
            if (!user.MaySend(req.Type ?? "")) return Results.Json(new { error = "Your role cannot send that command." }, statusCode: 403);
            var (cmd, error) = await CreateCommand(db, d!, req.Type!, req.Payload, user.UserName());
            if (error != null) return Results.BadRequest(new { error });
            audit.Log($"command.{req.Type!.ToLowerInvariant()}", d!.Name, Redact(req.Payload));
            await db.SaveChangesAsync();
            fcm.WakeInBackground(new[] { d.FcmToken });
            live.Publish("command", new { deviceId = d.Id }, d.Group);
            return Results.Ok(ToDto(cmd!));
        }).RequireAuthorization(OperatorPolicy);

        g.MapPost("/commands/bulk", async (BulkCommandRequest req, MdmDb db, Audit audit, ClaimsPrincipal user, Firebase fcm, LiveHub live) =>
        {
            if (CommandTypes.Destructive.Contains(req.Type))
                return Results.BadRequest(new { error = "Wipe and retire must be sent one device at a time." });
            if (!user.MaySend(req.Type)) return Results.Json(new { error = "Your role cannot send that command." }, statusCode: 403);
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
        }).RequireAuthorization(OperatorPolicy);

        // Broadcast a command to every device in a target (all / a static group / a smart group),
        // resolved server-side so the browser never sends device lists and scope/role are enforced here.
        g.MapPost("/commands/broadcast/preview", async (BroadcastRequest req, MdmDb db, ClaimsPrincipal user) =>
        {
            var (devices, _, error) = await ResolveBroadcast(db, user, req);
            return error != null ? Results.BadRequest(new { error }) : Results.Ok(new { count = devices.Count });
        }).RequireAuthorization(OperatorPolicy);

        g.MapPost("/commands/broadcast", async (BroadcastRequest req, MdmDb db, Audit audit, ClaimsPrincipal user, Firebase fcm, LiveHub live) =>
        {
            if (CommandTypes.Destructive.Contains((req.Type ?? "").ToUpperInvariant()))
                return Results.BadRequest(new { error = "Wipe and retire cannot be broadcast — send them one device at a time." });
            if (!user.MaySend(req.Type ?? "")) return Results.Json(new { error = "Your role cannot send that command." }, statusCode: 403);
            var (devices, label, error) = await ResolveBroadcast(db, user, req);
            if (error != null) return Results.BadRequest(new { error });
            if (devices.Count == 0) return Results.BadRequest(new { error = "No active devices match that target." });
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
        }).RequireAuthorization(OperatorPolicy);

        g.MapPost("/commands/{id:long}/cancel", async (long id, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var c = await db.Commands.FindAsync(id);
            if (c == null || !user.CanAccess(await db.Devices.FindAsync(c.DeviceId))) return Results.NotFound();
            if (!user.MaySend(c.Type)) return Results.Json(new { error = "Your role cannot cancel that command." }, statusCode: 403);
            if (c.Status != CommandStatus.Pending && c.Status != CommandStatus.Sent)
                return Results.BadRequest(new { error = "Only pending commands can be cancelled." });
            c.Status = CommandStatus.Cancelled;
            c.CompletedAt = DateTime.UtcNow;
            audit.Log("command.cancelled", c.Type, $"command {c.Id}");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(OperatorPolicy);
    }

    public const string OperatorPolicy = "Operator";

    private static string? Redact(JsonObject? payload)
    {
        if (payload == null) return null;
        var copy = JsonNode.Parse(payload.ToJsonString())!.AsObject();
        if (copy.ContainsKey("password")) copy["password"] = "***";
        return copy.ToJsonString();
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
