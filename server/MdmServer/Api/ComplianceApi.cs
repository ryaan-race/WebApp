using System.Security.Claims;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class ComplianceApi
{
    public record RuleRequest(string Name, bool Enabled, string Condition, int Threshold, int GraceMinutes, string Action, string? ActionMessage, string? Group);

    static string? Validate(RuleRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return "Name is required.";
        if (!ComplianceConditions.All.Contains(r.Condition)) return "Unknown condition.";
        if (!ComplianceActions.All.Contains(r.Action)) return "Unknown action.";
        if (r.GraceMinutes is < 0 or > 43200) return "Grace period must be 0 to 43200 minutes.";
        if (r.Condition is ComplianceConditions.PatchOlderThanDays or ComplianceConditions.OfflineHours or ComplianceConditions.LowStoragePercent && r.Threshold <= 0)
            return "Set a threshold above 0.";
        if (r.Action == ComplianceActions.Wipe && r.GraceMinutes < 60) return "Automatic wipe needs a grace period of at least 60 minutes.";
        return null;
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapGet("/compliance/rules", async (MdmDb db) =>
        {
            var open = await db.Violations.Where(v => v.ResolvedAt == null).GroupBy(v => v.RuleId)
                .Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
            return (await db.ComplianceRules.OrderBy(r => r.Name).ToListAsync())
                .Select(r => new { r.Id, r.Name, r.Enabled, r.Condition, r.Threshold, r.GraceMinutes, r.Action, r.ActionMessage, r.Group, r.CreatedAt, OpenViolations = open.GetValueOrDefault(r.Id) });
        });

        g.MapPost("/compliance/rules", async (RuleRequest req, MdmDb db, Audit audit, ComplianceEngine engine) =>
        {
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            var r = new ComplianceRule();
            Copy(req, r);
            db.ComplianceRules.Add(r);
            audit.Log("compliance.rule_created", r.Name, $"{r.Condition} -> {r.Action}");
            await db.SaveChangesAsync();
            await engine.EvaluateAll();
            return Results.Ok(new { r.Id });
        }).RequireAuthorization(Roles.Admin);

        g.MapPut("/compliance/rules/{id:int}", async (int id, RuleRequest req, MdmDb db, Audit audit, ComplianceEngine engine) =>
        {
            var r = await db.ComplianceRules.FindAsync(id);
            if (r == null) return Results.NotFound();
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            Copy(req, r);
            if (!r.Enabled)
                await db.Violations.Where(v => v.RuleId == id && v.ResolvedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(v => v.ResolvedAt, DateTime.UtcNow));
            audit.Log("compliance.rule_updated", r.Name, $"{r.Condition} -> {r.Action}, {(r.Enabled ? "on" : "off")}");
            await db.SaveChangesAsync();
            await engine.EvaluateAll();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapDelete("/compliance/rules/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var r = await db.ComplianceRules.FindAsync(id);
            if (r == null) return Results.NotFound();
            await db.Violations.Where(v => v.RuleId == id).ExecuteDeleteAsync();
            db.ComplianceRules.Remove(r);
            audit.Log("compliance.rule_deleted", r.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapGet("/compliance/violations", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var devices = await db.Devices.Filter(user).ToDictionaryAsync(d => d.Id, d => d.Name);
            var rules = await db.ComplianceRules.ToDictionaryAsync(r => r.Id, r => r);
            var open = await db.Violations.Where(v => v.ResolvedAt == null).OrderByDescending(v => v.DetectedAt).ToListAsync();
            return open.Where(v => devices.ContainsKey(v.DeviceId)).Select(v => new
            {
                v.Id, v.DeviceId, DeviceName = devices[v.DeviceId], v.RuleId,
                RuleName = rules.GetValueOrDefault(v.RuleId)?.Name, Action = rules.GetValueOrDefault(v.RuleId)?.Action,
                GraceMinutes = rules.GetValueOrDefault(v.RuleId)?.GraceMinutes,
                v.Details, v.DetectedAt, v.ActionTakenAt
            });
        });

        // ---- Alerts ----
        g.MapGet("/alerts", async (MdmDb db, ClaimsPrincipal user, bool? all) =>
        {
            var ids = (await db.Devices.Filter(user).Select(d => d.Id).ToListAsync()).ToHashSet();
            var scoped = Scope.Groups(user) != null;
            var q = db.Alerts.AsQueryable();
            if (all != true) q = q.Where(a => !a.Acknowledged);
            var list = await q.OrderByDescending(a => a.Id).Take(300).ToListAsync();
            var names = await db.Devices.Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name);
            return list.Where(a => !scoped || (a.DeviceId != null && ids.Contains(a.DeviceId.Value))).Take(200).Select(a => new
            {
                a.Id, a.At, a.Severity, a.Title, a.Details, a.DeviceId,
                DeviceName = a.DeviceId != null ? names.GetValueOrDefault(a.DeviceId.Value) : null, a.Acknowledged, a.AcknowledgedBy
            });
        });

        g.MapPost("/alerts/ack", async (List<long> ids, MdmDb db, ClaimsPrincipal user) =>
        {
            var visible = (await db.Devices.Filter(user).Select(d => d.Id).ToListAsync()).ToHashSet();
            var scoped = Scope.Groups(user) != null;
            var alerts = await db.Alerts.Where(a => ids.Contains(a.Id)).ToListAsync();
            foreach (var a in alerts.Where(a => !scoped || (a.DeviceId != null && visible.Contains(a.DeviceId.Value))))
            {
                a.Acknowledged = true;
                a.AcknowledgedBy = user.UserName();
            }
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(DevicesApi.OperatorPolicy);
    }

    static void Copy(RuleRequest req, ComplianceRule r)
    {
        r.Name = req.Name.Trim();
        r.Enabled = req.Enabled;
        r.Condition = req.Condition;
        r.Threshold = req.Threshold;
        r.GraceMinutes = req.GraceMinutes;
        r.Action = req.Action;
        r.ActionMessage = string.IsNullOrWhiteSpace(req.ActionMessage) ? null : req.ActionMessage.Trim();
        r.Group = string.IsNullOrWhiteSpace(req.Group) ? null : req.Group.Trim();
    }
}
