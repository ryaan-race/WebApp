using System.Security.Claims;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class GeofencesApi
{
    public record GeofenceRequest(string Name, double Latitude, double Longitude, int RadiusMeters,
        bool Enabled, bool AlertOnEnter, bool AlertOnExit, string? Group, string? Severity);

    static string? Validate(GeofenceRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return "Name is required.";
        if (r.Latitude is < -90 or > 90) return "Latitude must be between -90 and 90.";
        if (r.Longitude is < -180 or > 180) return "Longitude must be between -180 and 180.";
        if (r.RadiusMeters is < 25 or > 200000) return "Radius must be 25 m to 200 km.";
        if (!string.IsNullOrEmpty(r.Severity) && r.Severity is not ("info" or "warning" or "critical"))
            return "Severity must be info, warning or critical.";
        return null;
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapGet("/geofences", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var list = await db.Geofences.OrderBy(f => f.Name).ToListAsync();
            return list.Where(f => user.CanSeeGroup(f.Group)).Select(f => new
            {
                f.Id, f.Name, f.Latitude, f.Longitude, f.RadiusMeters, f.Enabled,
                f.AlertOnEnter, f.AlertOnExit, f.Group, f.Severity, f.CreatedAt
            });
        }).RequireAuthorization(Permissions.Location);

        g.MapPost("/geofences", async (GeofenceRequest req, MdmDb db, Audit audit) =>
        {
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            var f = new Geofence();
            Copy(req, f);
            db.Geofences.Add(f);
            audit.Log("geofence.created", f.Name, $"{f.RadiusMeters} m @ {f.Latitude:F5},{f.Longitude:F5}");
            await db.SaveChangesAsync();
            return Results.Ok(new { f.Id });
        }).RequireAuthorization(Permissions.GeofencesManage);

        g.MapPut("/geofences/{id:int}", async (int id, GeofenceRequest req, MdmDb db, Audit audit) =>
        {
            var f = await db.Geofences.FindAsync(id);
            if (f == null) return Results.NotFound();
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            Copy(req, f);
            audit.Log("geofence.updated", f.Name, $"{f.RadiusMeters} m, {(f.Enabled ? "on" : "off")}");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.GeofencesManage);

        g.MapDelete("/geofences/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var f = await db.Geofences.FindAsync(id);
            if (f == null) return Results.NotFound();
            await db.GeofenceEvents.Where(e => e.GeofenceId == id).ExecuteDeleteAsync();
            db.Geofences.Remove(f);
            audit.Log("geofence.deleted", f.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.GeofencesManage);

        // Recent enter/exit events, scoped to the devices the user can see.
        g.MapGet("/geofences/events", async (MdmDb db, ClaimsPrincipal user, int? limit) =>
        {
            var take = Math.Clamp(limit ?? 100, 1, 500);
            var devices = await db.Devices.Filter(user).ToDictionaryAsync(d => d.Id, d => d.Name);
            var fences = await db.Geofences.ToDictionaryAsync(f => f.Id, f => f.Name);
            var events = await db.GeofenceEvents.OrderByDescending(e => e.Id).Take(take * 2).ToListAsync();
            return events.Where(e => devices.ContainsKey(e.DeviceId)).Take(take).Select(e => new
            {
                e.Id, e.DeviceId, DeviceName = devices[e.DeviceId], e.GeofenceId,
                GeofenceName = fences.GetValueOrDefault(e.GeofenceId, "(deleted)"),
                e.Type, e.Latitude, e.Longitude, e.At
            });
        }).RequireAuthorization(Permissions.Location);
    }

    static void Copy(GeofenceRequest req, Geofence f)
    {
        f.Name = req.Name.Trim();
        f.Latitude = req.Latitude;
        f.Longitude = req.Longitude;
        f.RadiusMeters = req.RadiusMeters;
        f.Enabled = req.Enabled;
        f.AlertOnEnter = req.AlertOnEnter;
        f.AlertOnExit = req.AlertOnExit;
        f.Group = string.IsNullOrWhiteSpace(req.Group) ? null : req.Group.Trim();
        f.Severity = string.IsNullOrEmpty(req.Severity) ? "warning" : req.Severity;
    }
}
