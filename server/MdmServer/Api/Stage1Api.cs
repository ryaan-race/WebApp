using System.Security.Claims;
using System.Text.Json.Nodes;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>Helpers for second-admin approval of risky actions (erase, remove management, broadcast).</summary>
public static class Approvals
{
    /// <summary>Single-device commands that need a second admin when approvals are on.</summary>
    public static bool Needs(string type) => CommandTypes.Destructive.Contains((type ?? "").ToUpperInvariant());

    public static async Task<bool> Enabled(MdmDb db) =>
        (await db.Settings.FindAsync(SettingKeys.ApprovalsEnabled))?.Value == "1";

    public static PendingAction QueueCommand(MdmDb db, Device d, string type, JsonObject? payload, string? reason, string actor)
    {
        var pa = new PendingAction
        {
            Kind = "command", CommandType = type.ToUpperInvariant(), DeviceId = d.Id, Target = d.Name,
            PayloadJson = payload?.ToJsonString(), Reason = Blank(reason), RequestedBy = actor
        };
        db.PendingActions.Add(pa);
        return pa;
    }

    public static PendingAction QueueBroadcast(MdmDb db, DevicesApi.BroadcastRequest req, string target, string? reason, string actor)
    {
        var pa = new PendingAction
        {
            Kind = "broadcast", CommandType = (req.Type ?? "").ToUpperInvariant(), Target = target,
            PayloadJson = req.Payload?.ToJsonString(),
            BroadcastJson = System.Text.Json.JsonSerializer.Serialize(new { req.TargetType, req.TargetValue }),
            Reason = Blank(reason), RequestedBy = actor
        };
        db.PendingActions.Add(pa);
        return pa;
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public static class Stage1Api
{
    public record HandoverRequest(string Type, string Person, string? Note, string? Condition);
    public record ApprovalDecision(string? Reason);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        // ---------- Feature 1: staff handover ----------
        g.MapGet("/devices/{id:guid}/handovers", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
        {
            if (!user.CanAccess(await db.Devices.FindAsync(id))) return Results.NotFound();
            var rows = await db.Handovers.Where(h => h.DeviceId == id).OrderByDescending(h => h.At).Take(100)
                .Select(h => new { h.Id, h.Type, h.Person, h.Note, h.Condition, h.At, h.By }).ToListAsync();
            return Results.Ok(rows);
        });

        g.MapPost("/devices/{id:guid}/handover", async (Guid id, HandoverRequest req, MdmDb db, Audit audit, ClaimsPrincipal user, LiveHub live) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            if (!user.Can(Permissions.DevicesEdit)) return Results.Json(new { error = "You are not allowed to edit devices." }, statusCode: 403);
            var type = req.Type == "Returned" ? "Returned" : "Issued";
            var person = (req.Person ?? "").Trim();
            if (person == "") return Results.BadRequest(new { error = "Enter the person's name." });
            db.Handovers.Add(new HandoverEvent
            {
                DeviceId = id, Type = type, Person = person,
                Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
                Condition = string.IsNullOrWhiteSpace(req.Condition) ? null : req.Condition.Trim(),
                By = user.UserName()
            });
            // Issuing sets the current holder; returning clears it.
            if (type == "Issued")
            {
                d!.OwnerName = person;
                d.AssignedSince = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(req.Condition)) d.IssueCondition = req.Condition.Trim();
            }
            else
            {
                d!.OwnerName = null;
                d.AssignedSince = null;
            }
            audit.Log("device.handover", d.Name, $"{type} · {person}");
            await db.SaveChangesAsync();
            live.Publish("device", new { id = d.Id }, d.Group);
            return Results.Ok();
        });

        // ---------- Feature 16: one timeline per phone ----------
        g.MapGet("/devices/{id:guid}/timeline", async (Guid id, MdmDb db, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            var items = new List<TimelineItem>();

            foreach (var c in await db.Commands.Where(c => c.DeviceId == id).OrderByDescending(c => c.Id).Take(60).ToListAsync())
                items.Add(new(c.CompletedAt ?? c.SentAt ?? c.CreatedAt, "command", CommandLabel(c.Type) + (c.CreatedBy != null ? $" by {c.CreatedBy}" : ""),
                    c.Status + (c.Type == CommandTypes.Locate && !user.Can(Permissions.Location) ? "" : c.Result != null ? $" · {Trim(c.Result, 80)}" : ""),
                    c.Status == CommandStatus.Failed ? "bad" : c.Status == CommandStatus.Succeeded ? "ok" : "info"));

            foreach (var a in await db.Alerts.Where(a => a.DeviceId == id).OrderByDescending(a => a.Id).Take(40).ToListAsync())
                items.Add(new(a.At, "alert", a.Title, a.Details, a.Severity == "critical" ? "bad" : a.Severity == "warning" ? "warn" : "info"));

            if (user.Can(Permissions.Activity))
                foreach (var e in await db.AppEvents.Where(e => e.DeviceId == id).OrderByDescending(e => e.Id).Take(40).ToListAsync())
                    items.Add(new(e.At, "app", $"{e.Label ?? e.PackageName} {e.Type.ToLowerInvariant()}",
                        e.VersionName == null ? e.PackageName : $"{e.PackageName} · {e.VersionName}", "muted"));

            if (user.Can(Permissions.Location))
            {
                var fences = await db.Geofences.ToDictionaryAsync(f => f.Id, f => f.Name);
                foreach (var e in await db.GeofenceEvents.Where(e => e.DeviceId == id).OrderByDescending(e => e.Id).Take(30).ToListAsync())
                    items.Add(new(e.At, "geofence", $"{(e.Type == GeofenceEventTypes.Enter ? "Entered" : "Left")} \u201c{fences.GetValueOrDefault(e.GeofenceId, "a zone")}\u201d", "Geofence", "muted"));
            }

            if (user.Can(Permissions.Compliance))
            {
                var rules = await db.ComplianceRules.ToDictionaryAsync(r => r.Id, r => r.Name);
                foreach (var v in await db.Violations.Where(v => v.DeviceId == id).OrderByDescending(v => v.Id).Take(30).ToListAsync())
                    items.Add(new(v.DetectedAt, "compliance", $"Not compliant · {rules.GetValueOrDefault(v.RuleId, "rule")}", Trim(v.Details, 80), "warn"));
            }

            foreach (var h in await db.Handovers.Where(h => h.DeviceId == id).OrderByDescending(h => h.Id).Take(20).ToListAsync())
                items.Add(new(h.At, "handover", $"{h.Type} {(h.Type == "Issued" ? "to" : "by")} {h.Person}", h.Note ?? h.Condition, h.Type == "Issued" ? "ok" : "muted"));

            var ordered = items.OrderByDescending(i => i.At).Take(120)
                .Select(i => new { at = i.At, kind = i.Kind, title = i.Title, sub = i.Sub, tone = i.Tone });
            return Results.Ok(ordered);
        });

        // ---------- Feature 8: approvals ----------
        var ap = g.MapGroup("/approvals").RequireAuthorization(Roles.Admin);

        ap.MapGet("/", async (MdmDb db) =>
            Results.Ok(await db.PendingActions.Where(a => a.Status == "Pending").OrderByDescending(a => a.Id)
                .Select(a => new { a.Id, a.Kind, a.CommandType, a.Target, a.Reason, a.RequestedBy, a.RequestedAt }).ToListAsync()));

        ap.MapGet("/count", async (MdmDb db) => Results.Ok(new { pending = await db.PendingActions.CountAsync(a => a.Status == "Pending") }));

        ap.MapPost("/{id:long}/approve", async (long id, MdmDb db, Audit audit, ClaimsPrincipal user, Firebase fcm, LiveHub live) =>
        {
            var pa = await db.PendingActions.FindAsync(id);
            if (pa == null || pa.Status != "Pending") return Results.NotFound();
            if (pa.RequestedBy == user.UserName())
                return Results.BadRequest(new { error = "Another admin must approve this. You cannot approve your own request." });
            var payload = pa.PayloadJson == null ? null : JsonNode.Parse(pa.PayloadJson) as JsonObject;
            if (pa.Kind == "command")
            {
                var d = await db.Devices.FindAsync(pa.DeviceId);
                if (d == null) return Results.BadRequest(new { error = "That device no longer exists." });
                var (cmd, err) = await DevicesApi.CreateCommand(db, d, pa.CommandType, payload, pa.RequestedBy);
                if (err != null) return Results.BadRequest(new { error = err });
                fcm.WakeInBackground(new[] { d.FcmToken });
                live.Publish("command", new { deviceId = d.Id }, d.Group);
            }
            else
            {
                var bt = pa.BroadcastJson == null ? null : JsonNode.Parse(pa.BroadcastJson);
                var req = new DevicesApi.BroadcastRequest(bt?["TargetType"]?.GetValue<string>() ?? "all", bt?["TargetValue"]?.GetValue<string>(), pa.CommandType, payload);
                var (devices, _, rerr) = await DevicesApi.ResolveBroadcast(db, user, req);
                if (rerr != null) return Results.BadRequest(new { error = rerr });
                foreach (var d in devices) await DevicesApi.CreateCommand(db, d, pa.CommandType, payload, pa.RequestedBy);
                fcm.WakeInBackground(devices.Select(d => d.FcmToken));
                foreach (var d in devices) live.Publish("command", new { deviceId = d.Id }, d.Group);
            }
            pa.Status = "Approved"; pa.DecidedBy = user.UserName(); pa.DecidedAt = DateTime.UtcNow;
            audit.Log("approval.approved", pa.Target, pa.CommandType);
            await db.SaveChangesAsync();
            live.Publish("approval", new { id = pa.Id }, null);
            return Results.Ok();
        });

        ap.MapPost("/{id:long}/decline", async (long id, ApprovalDecision req, MdmDb db, Audit audit, ClaimsPrincipal user, LiveHub live) =>
        {
            var pa = await db.PendingActions.FindAsync(id);
            if (pa == null || pa.Status != "Pending") return Results.NotFound();
            pa.Status = "Declined"; pa.DecidedBy = user.UserName(); pa.DecidedAt = DateTime.UtcNow;
            audit.Log("approval.declined", pa.Target, pa.CommandType);
            await db.SaveChangesAsync();
            live.Publish("approval", new { id = pa.Id }, null);
            return Results.Ok();
        });

        // The requester may cancel their own still-pending request.
        ap.MapPost("/{id:long}/cancel", async (long id, MdmDb db, Audit audit, ClaimsPrincipal user, LiveHub live) =>
        {
            var pa = await db.PendingActions.FindAsync(id);
            if (pa == null || pa.Status != "Pending") return Results.NotFound();
            if (pa.RequestedBy != user.UserName()) return Results.Json(new { error = "Only the person who asked can cancel it." }, statusCode: 403);
            pa.Status = "Cancelled"; pa.DecidedAt = DateTime.UtcNow;
            audit.Log("approval.cancelled", pa.Target, pa.CommandType);
            await db.SaveChangesAsync();
            live.Publish("approval", new { id = pa.Id }, null);
            return Results.Ok();
        });

        // ---------- Feature 10: signed-in devices ----------
        g.MapGet("/account/sessions", async (MdmDb db, ClaimsPrincipal principal) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == principal.UserName());
            if (user == null) return Results.Unauthorized();
            var currentSid = principal.FindFirstValue(AuthApi.SessionClaim);
            var rows = await db.UserSessions.Where(s => s.UserId == user.Id && s.RevokedAt == null)
                .OrderByDescending(s => s.LastSeenAt).Take(50).ToListAsync();
            return Results.Ok(rows.Select(s => new
            {
                s.Id, s.Ip, Browser = DescribeAgent(s.UserAgent), s.CreatedAt, s.LastSeenAt,
                Current = s.Id.ToString() == currentSid
            }));
        });

        g.MapPost("/account/sessions/{sid:guid}/signout", async (Guid sid, MdmDb db, ClaimsPrincipal principal, Audit audit) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == principal.UserName());
            if (user == null) return Results.Unauthorized();
            var n = await db.UserSessions.Where(s => s.Id == sid && s.UserId == user.Id && s.RevokedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.RevokedAt, DateTime.UtcNow));
            if (n > 0) { audit.Log("session.signed_out", "one device"); await db.SaveChangesAsync(); }
            return Results.Ok();
        });

        g.MapPost("/account/sessions/signout-others", async (MdmDb db, ClaimsPrincipal principal, Audit audit) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == principal.UserName());
            if (user == null) return Results.Unauthorized();
            var currentSid = principal.FindFirstValue(AuthApi.SessionClaim);
            Guid.TryParse(currentSid, out var keep);
            await db.UserSessions.Where(s => s.UserId == user.Id && s.RevokedAt == null && s.Id != keep)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.RevokedAt, DateTime.UtcNow));
            audit.Log("session.signed_out", "all other devices");
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        // ---------- Features 5 & 8: feature settings ----------
        g.MapGet("/feature-settings", async (SettingsStore s) => Results.Ok(new
        {
            lowBatteryEnabled = await s.Get(SettingKeys.LowBatteryEnabled) == "1",
            lowBatteryThreshold = int.TryParse(await s.Get(SettingKeys.LowBatteryThreshold), out var t) ? t : 15,
            approvalsEnabled = await s.Get(SettingKeys.ApprovalsEnabled) == "1"
        }));

        g.MapPost("/feature-settings", async (FeatureSettingsRequest req, SettingsStore s, Audit audit, MdmDb db) =>
        {
            // With one admin nobody could ever approve, so every erase would wait for good.
            if (req.ApprovalsEnabled == true && await db.Users.CountAsync(u => u.Role == Roles.Admin && !u.Disabled) < 2)
                return Results.BadRequest(new { error = "Add a second admin first, under Users and access. Nobody can approve their own request." });
            if (req.LowBatteryEnabled.HasValue) await s.Set(SettingKeys.LowBatteryEnabled, req.LowBatteryEnabled.Value ? "1" : null);
            if (req.LowBatteryThreshold.HasValue) await s.Set(SettingKeys.LowBatteryThreshold, Math.Clamp(req.LowBatteryThreshold.Value, 1, 100).ToString());
            if (req.ApprovalsEnabled.HasValue) await s.Set(SettingKeys.ApprovalsEnabled, req.ApprovalsEnabled.Value ? "1" : null);
            audit.Log("settings.features_updated", "");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);
    }

    public record FeatureSettingsRequest(bool? LowBatteryEnabled, int? LowBatteryThreshold, bool? ApprovalsEnabled);

    record TimelineItem(DateTime At, string Kind, string Title, string? Sub, string Tone);

    static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "\u2026";

    static string CommandLabel(string type) => type switch
    {
        CommandTypes.Wipe => "Erase (factory reset) sent",
        CommandTypes.Retire => "Remove management sent",
        CommandTypes.Lock => "Lock sent",
        CommandTypes.Locate => "Locate sent",
        CommandTypes.Ring => "Ring sent",
        CommandTypes.Reboot => "Reboot sent",
        CommandTypes.Message => "Message sent",
        CommandTypes.Sync => "Sync sent",
        CommandTypes.InstallApp => "App install sent",
        _ => Humanize(type) + " sent"
    };

    /// <summary>LOST_MODE_ON reads as "Lost mode on", so a new command type never shows its raw code.</summary>
    static string Humanize(string type)
    {
        var s = type.Replace('_', ' ').ToLowerInvariant();
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>A short, friendly description of a browser/OS from its User-Agent string.</summary>
    static string DescribeAgent(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return "Unknown device";
        var os = ua.Contains("Windows") ? "Windows" : ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS"
            : ua.Contains("Android") ? "Android" : ua.Contains("Mac OS") ? "Mac" : ua.Contains("Linux") ? "Linux" : "Device";
        var br = ua.Contains("Edg") ? "Edge" : ua.Contains("OPR") || ua.Contains("Opera") ? "Opera"
            : ua.Contains("Chrome") ? "Chrome" : ua.Contains("Firefox") ? "Firefox" : ua.Contains("Safari") ? "Safari" : "Browser";
        return $"{os} \u00b7 {br}";
    }
}
