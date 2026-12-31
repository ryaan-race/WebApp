using System.Security.Claims;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>
/// Stage 3 admin endpoints: staff help requests (Feature 6) and shared work contacts (Feature 12).
/// Mobile-data usage (Feature 3) is read through DevicesApi (/devices/{id}/data-usage).
/// </summary>
public static class Stage3Api
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        // ---------- Feature 6: staff help requests ----------
        g.MapGet("/help-requests", async (MdmDb db, ClaimsPrincipal user, bool? all) =>
        {
            var q = db.HelpRequests.AsQueryable();
            if (all != true) q = q.Where(h => h.ResolvedAt == null);
            var rows = await q.OrderByDescending(h => h.Id).Take(200)
                .Select(h => new { h.Id, h.DeviceId, h.DeviceName, h.OwnerName, h.Group, h.Category, h.Message, h.CreatedAt, h.ResolvedAt, h.ResolvedBy })
                .ToListAsync();
            // Respect group scoping: only show requests for devices the user may see.
            rows = rows.Where(r => user.CanSeeGroup(r.Group)).ToList();
            return Results.Ok(rows);
        }).RequireAuthorization(Permissions.Alerts);

        g.MapGet("/help-requests/count", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var open = await db.HelpRequests.Where(h => h.ResolvedAt == null)
                .Select(h => h.Group).ToListAsync();
            return Results.Ok(new { open = open.Count(gr => user.CanSeeGroup(gr)) });
        }).RequireAuthorization(Permissions.Alerts);

        g.MapPost("/help-requests/{id:long}/resolve", async (long id, MdmDb db, Audit audit, ClaimsPrincipal user, LiveHub live) =>
        {
            var h = await db.HelpRequests.FindAsync(id);
            if (h == null) return Results.NotFound();
            if (!user.CanSeeGroup(h.Group)) return Results.NotFound();
            if (h.ResolvedAt == null)
            {
                h.ResolvedAt = DateTime.UtcNow;
                h.ResolvedBy = user.UserName();
                audit.Log("help.resolved", h.DeviceName, h.Category);
                await db.SaveChangesAsync();
                live.Publish("help", new { deviceId = h.DeviceId }, h.Group);
            }
            return Results.Ok();
        }).RequireAuthorization(Permissions.AlertsAck);

        g.MapPost("/help-requests/{id:long}/reopen", async (long id, MdmDb db, ClaimsPrincipal user, LiveHub live) =>
        {
            var h = await db.HelpRequests.FindAsync(id);
            if (h == null) return Results.NotFound();
            if (!user.CanSeeGroup(h.Group)) return Results.NotFound();
            h.ResolvedAt = null; h.ResolvedBy = null;
            await db.SaveChangesAsync();
            live.Publish("help", new { deviceId = h.DeviceId }, h.Group);
            return Results.Ok();
        }).RequireAuthorization(Permissions.AlertsAck);

        // ---------- Feature 12: shared work contacts ----------
        // Visible to any signed-in admin user (so the staff portal/agent sync can be explained); managed by admins.
        g.MapGet("/work-contacts", async (MdmDb db) =>
            Results.Ok(await db.WorkContacts.OrderBy(c => c.Sort).ThenBy(c => c.Name)
                .Select(c => new { c.Id, c.Name, c.Phone, c.Email, c.Title, c.Sort }).ToListAsync()));

        g.MapPost("/work-contacts", async (ContactBody req, MdmDb db, Audit audit) =>
        {
            var err = Validate(req);
            if (err != null) return Results.BadRequest(new { error = err });
            var max = await db.WorkContacts.MaxAsync(c => (int?)c.Sort) ?? 0;
            var c = new WorkContact
            {
                Name = req.Name!.Trim(), Phone = req.Phone!.Trim(),
                Email = Blank(req.Email), Title = Blank(req.Title), Sort = max + 1
            };
            db.WorkContacts.Add(c);
            audit.Log("contact.added", c.Name);
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id });
        }).RequireAuthorization(Roles.Admin);

        g.MapPut("/work-contacts/{id:int}", async (int id, ContactBody req, MdmDb db, Audit audit) =>
        {
            var c = await db.WorkContacts.FindAsync(id);
            if (c == null) return Results.NotFound();
            var err = Validate(req);
            if (err != null) return Results.BadRequest(new { error = err });
            c.Name = req.Name!.Trim(); c.Phone = req.Phone!.Trim();
            c.Email = Blank(req.Email); c.Title = Blank(req.Title);
            if (req.Sort.HasValue) c.Sort = req.Sort.Value;
            c.UpdatedAt = DateTime.UtcNow;
            audit.Log("contact.updated", c.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapDelete("/work-contacts/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var c = await db.WorkContacts.FindAsync(id);
            if (c == null) return Results.NotFound();
            db.WorkContacts.Remove(c);
            audit.Log("contact.removed", c.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);
    }

    static string? Validate(ContactBody req)
    {
        if (string.IsNullOrWhiteSpace(req.Name)) return "A name is required.";
        if (string.IsNullOrWhiteSpace(req.Phone)) return "A phone number is required.";
        if (req.Name.Trim().Length > 120) return "That name is too long.";
        if (req.Phone.Trim().Length > 40) return "That phone number is too long.";
        return Emails.Error(req.Email);
    }

    static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public record ContactBody(string? Name, string? Phone, string? Email, string? Title, int? Sort);
}
