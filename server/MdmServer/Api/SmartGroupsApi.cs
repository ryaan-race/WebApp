using System.Security.Claims;
using System.Text.Json;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>
/// Smart (dynamic) device groups: membership is computed live from rules, not assigned.
/// Read is open to any signed-in user (scoped to the devices they can see); write is admin-only.
/// </summary>
public static class SmartGroupsApi
{
    public record SmartGroupRequest(string Name, string? Description, string? Match, List<SmartGroupEval.Rule>? Rules);

    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    static string? Validate(SmartGroupRequest r, out List<SmartGroupEval.Rule> rules)
    {
        rules = r.Rules ?? new();
        if (string.IsNullOrWhiteSpace(r.Name)) return "Name is required.";
        if (!string.IsNullOrEmpty(r.Match) && r.Match is not ("all" or "any")) return "Match must be all or any.";
        return SmartGroupEval.Validate(rules);
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        // Field metadata so the console rule builder stays in sync with the evaluator.
        g.MapGet("/smart-groups/fields", (ClaimsPrincipal user) => new
        {
            fields = SmartGroupEval.Fields.Select(f => new { f.Key, f.Label, f.Type, ops = SmartGroupEval.OpsFor(f.Type) })
        });

        // List groups with a live member count (scoped to the user's devices).
        g.MapGet("/smart-groups", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var groups = await db.SmartGroups.OrderBy(x => x.Name).ToListAsync();
            var (devices, violating) = await LoadDevices(db, user);
            return groups.Select(gr => new
            {
                gr.Id, gr.Name, gr.Description, gr.Match, gr.CreatedAt,
                rules = SmartGroupEval.Parse(gr.RulesJson),
                memberCount = devices.Count(d => SmartGroupEval.Matches(gr, d.dev, d.online, d.compliant))
            });
        });

        // One group with its matching devices.
        g.MapGet("/smart-groups/{id:int}", async (int id, MdmDb db, ClaimsPrincipal user) =>
        {
            var gr = await db.SmartGroups.FindAsync(id);
            if (gr == null) return Results.NotFound();
            var (devices, _) = await LoadDevices(db, user);
            var members = devices.Where(d => SmartGroupEval.Matches(gr, d.dev, d.online, d.compliant))
                .Select(d => new
                {
                    d.dev.Id, d.dev.Name, d.dev.Group, d.dev.Manufacturer, d.dev.Model,
                    d.dev.AndroidVersion, d.dev.BatteryLevel, online = d.online, compliant = d.compliant,
                    d.dev.LastSeenAt
                }).OrderBy(d => d.Name).ToList();
            return Results.Ok(new
            {
                gr.Id, gr.Name, gr.Description, gr.Match, gr.CreatedAt,
                rules = SmartGroupEval.Parse(gr.RulesJson), members
            });
        });

        // Live count for an unsaved rule set, so the builder can preview membership.
        g.MapPost("/smart-groups/preview", async (SmartGroupRequest req, MdmDb db, ClaimsPrincipal user) =>
        {
            var rules = req.Rules ?? new();
            var error = SmartGroupEval.Validate(rules);
            if (error != null) return Results.BadRequest(new { error });
            var probe = new SmartGroup { Match = req.Match == "any" ? "any" : "all", RulesJson = JsonSerializer.Serialize(rules, Web) };
            var (devices, _) = await LoadDevices(db, user);
            return Results.Ok(new { memberCount = devices.Count(d => SmartGroupEval.Matches(probe, d.dev, d.online, d.compliant)) });
        });

        g.MapPost("/smart-groups", async (SmartGroupRequest req, MdmDb db, Audit audit) =>
        {
            var error = Validate(req, out var rules);
            if (error != null) return Results.BadRequest(new { error });
            var gr = new SmartGroup { Name = req.Name.Trim() };
            Copy(req, rules, gr);
            db.SmartGroups.Add(gr);
            audit.Log("smartgroup.created", gr.Name, $"{rules.Count} rule(s), match {gr.Match}");
            await db.SaveChangesAsync();
            return Results.Ok(new { gr.Id });
        }).RequireAuthorization(Permissions.GroupsManage);

        g.MapPut("/smart-groups/{id:int}", async (int id, SmartGroupRequest req, MdmDb db, Audit audit) =>
        {
            var gr = await db.SmartGroups.FindAsync(id);
            if (gr == null) return Results.NotFound();
            var error = Validate(req, out var rules);
            if (error != null) return Results.BadRequest(new { error });
            Copy(req, rules, gr);
            audit.Log("smartgroup.updated", gr.Name, $"{rules.Count} rule(s), match {gr.Match}");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.GroupsManage);

        g.MapDelete("/smart-groups/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var gr = await db.SmartGroups.FindAsync(id);
            if (gr == null) return Results.NotFound();
            db.SmartGroups.Remove(gr);
            audit.Log("smartgroup.deleted", gr.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.GroupsManage);
    }

    static void Copy(SmartGroupRequest req, List<SmartGroupEval.Rule> rules, SmartGroup gr)
    {
        gr.Name = req.Name.Trim();
        gr.Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
        gr.Match = req.Match == "any" ? "any" : "all";
        gr.RulesJson = JsonSerializer.Serialize(rules, Web);
    }

    static async Task<(List<(Device dev, bool online, bool compliant)> rows, HashSet<Guid> violating)> LoadDevices(MdmDb db, ClaimsPrincipal user)
    {
        var violating = await DevicesApi.Violating(db);
        var devices = await db.Devices.Filter(user).Where(d => d.Status == DeviceStatus.Active).Include(d => d.Policy).ToListAsync();
        var rows = devices.Select(d => (d, DevicesApi.IsOnline(d), DevicesApi.IsCompliant(d, violating))).ToList();
        return (rows, violating);
    }
}
