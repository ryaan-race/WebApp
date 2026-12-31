using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>Access plans: named sets of permissions that admins give to console users.</summary>
public static class AccessApi
{
    public record PlanRequest(string? Name, string? Description, List<string>? Permissions);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/access").RequireAuthorization(Roles.Admin);

        // The permission catalog, the built-in plans and the custom ones, with how many users each has.
        g.MapGet("", async (MdmDb db) =>
        {
            var users = await db.Users.Select(u => new { u.Role, u.AccessPlanId }).ToListAsync();
            var plans = await db.AccessPlans.OrderBy(p => p.Name).ToListAsync();
            return new
            {
                permissions = Permissions.All,
                builtIn = new[]
                {
                    (Roles.Admin, "Everything, including settings, users and backups"),
                    (Roles.Helpdesk, "Everyday support: lock, locate, message, passcode, reboot, lost mode"),
                    (Roles.Viewer, "Can look at everything except enrollment codes, but change nothing")
                }.Select(r => new { role = r.Item1, name = r.Item1, description = r.Item2, permissions = Permissions.ForRole(r.Item1),
                    userCount = users.Count(u => u.AccessPlanId == null && u.Role == r.Item1) }),
                plans = plans.Select(p => new { p.Id, p.Name, p.Description, permissions = Permissions.Split(p.Permissions), p.UpdatedAt,
                    userCount = users.Count(u => u.AccessPlanId == p.Id) })
            };
        });

        g.MapPost("/plans", async (PlanRequest req, MdmDb db, Audit audit) =>
        {
            var p = new AccessPlan();
            if (await Apply(p, req, db) is { } error) return Results.BadRequest(new { error });
            db.AccessPlans.Add(p);
            audit.Log("access.plan_created", p.Name, p.Permissions);
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id });
        });

        g.MapPut("/plans/{id:int}", async (int id, PlanRequest req, MdmDb db, Audit audit, LiveHub live) =>
        {
            var p = await db.AccessPlans.FindAsync(id);
            if (p == null) return Results.NotFound();
            var before = Permissions.Split(p.Permissions);
            if (await Apply(p, req, db) is { } error) return Results.BadRequest(new { error });
            var after = Permissions.Split(p.Permissions);
            audit.Log("access.plan_updated", p.Name, $"added: {List(after.Except(before))}; removed: {List(before.Except(after))}");
            await db.SaveChangesAsync();
            live.AccessChanged();
            return Results.Ok();
        });

        g.MapDelete("/plans/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var p = await db.AccessPlans.FindAsync(id);
            if (p == null) return Results.NotFound();
            var n = await db.Users.CountAsync(u => u.AccessPlanId == id);
            if (n > 0) return Results.Conflict(new { error = $"{n} user{(n == 1 ? " is" : "s are")} on this plan. Move them to another plan first." });
            db.AccessPlans.Remove(p);
            audit.Log("access.plan_deleted", p.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }

    static string List(IEnumerable<string> keys) => string.Join(", ", keys) is { Length: > 0 } s ? s : "none";

    static async Task<string?> Apply(AccessPlan p, PlanRequest req, MdmDb db)
    {
        var name = (req.Name ?? "").Trim();
        if (name.Length is < 2 or > 60) return "Give the plan a name of 2 to 60 characters.";
        if (Roles.All.Contains(name, StringComparer.OrdinalIgnoreCase)) return "That name belongs to a built-in plan.";
        if (await db.AccessPlans.AnyAsync(x => x.Id != p.Id && x.Name.ToLower() == name.ToLower())) return "A plan with that name already exists.";
        p.Name = name;
        p.Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
        p.Permissions = Permissions.Join(Permissions.WithNeeds((req.Permissions ?? []).Where(k => k != null))) ?? "";
        p.UpdatedAt = DateTime.UtcNow;
        return null;
    }
}
