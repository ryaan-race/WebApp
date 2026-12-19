using System.Security.Claims;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>Read-only API keys so external systems can pull device and alert data over HTTP.
/// Admins manage the keys (create/revoke) under /api/api-keys; the data itself is served from the
/// unauthenticated /api/v1 group, which authenticates with the key instead of a login cookie.</summary>
public static class ApiKeysApi
{
    public record CreateKeyRequest(string Name);
    const string Prefix = "mdmk_";

    public static void Map(WebApplication app)
    {
        // ---------- key management (admin, cookie-authenticated) ----------
        var g = app.MapGroup("/api/api-keys").RequireAuthorization(Roles.Admin);

        g.MapGet("", async (MdmDb db) =>
            (await db.ApiKeys.OrderByDescending(k => k.Id).ToListAsync()).Select(k => new
            {
                k.Id, k.Name, k.Prefix, k.CreatedBy, k.CreatedAt, k.LastUsedAt,
                revoked = k.RevokedAt != null, k.RevokedAt
            }));

        g.MapPost("", async (CreateKeyRequest req, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Give the key a name." });
            var secret = Prefix + Security.NewToken(32);
            var key = new ApiKey
            {
                Name = req.Name.Trim(),
                KeyHash = Security.Sha256Hex(secret),
                Prefix = secret[..Math.Min(12, secret.Length)],
                CreatedBy = user.UserName(),
            };
            db.ApiKeys.Add(key);
            audit.Log("apikey.created", key.Name);
            await db.SaveChangesAsync();
            // The plaintext key is returned ONCE here and never stored or shown again.
            return Results.Ok(new { key.Id, key.Name, key.Prefix, secret });
        });

        g.MapDelete("/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var key = await db.ApiKeys.FindAsync(id);
            if (key == null) return Results.NotFound();
            if (key.RevokedAt == null) { key.RevokedAt = DateTime.UtcNow; audit.Log("apikey.revoked", key.Name); await db.SaveChangesAsync(); }
            return Results.Ok();
        });

        // ---------- read-only data API (key-authenticated) ----------
        var v1 = app.MapGroup("/api/v1");

        v1.MapGet("/devices", async (HttpContext ctx, MdmDb db) =>
        {
            if (await Authenticate(ctx, db) == null) return Unauthorized();
            var violating = await DevicesApi.Violating(db);
            var devices = await db.Devices.Include(d => d.Policy).Where(d => d.Status == DeviceStatus.Active).OrderBy(d => d.Name).ToListAsync();
            return Results.Ok(devices.Select(d => PublicDevice(d, violating)));
        });

        v1.MapGet("/devices/{id:guid}", async (Guid id, HttpContext ctx, MdmDb db) =>
        {
            if (await Authenticate(ctx, db) == null) return Unauthorized();
            var d = await db.Devices.Include(x => x.Policy).FirstOrDefaultAsync(x => x.Id == id);
            return d == null ? Results.NotFound() : Results.Ok(PublicDevice(d, await DevicesApi.Violating(db)));
        });

        v1.MapGet("/alerts", async (HttpContext ctx, MdmDb db, bool? all) =>
        {
            if (await Authenticate(ctx, db) == null) return Unauthorized();
            var q = db.Alerts.AsQueryable();
            if (all != true) q = q.Where(a => !a.Acknowledged);
            var list = await q.OrderByDescending(a => a.Id).Take(500).ToListAsync();
            var names = await db.Devices.ToDictionaryAsync(d => d.Id, d => d.Name);
            return Results.Ok(list.Select(a => new
            {
                a.Id, a.At, a.Severity, a.Title, a.Details, a.DeviceId,
                deviceName = a.DeviceId != null ? names.GetValueOrDefault(a.DeviceId.Value) : null, a.Acknowledged
            }));
        });

        v1.MapGet("/summary", async (HttpContext ctx, MdmDb db) =>
        {
            if (await Authenticate(ctx, db) == null) return Unauthorized();
            var violating = await DevicesApi.Violating(db);
            var devices = await db.Devices.Where(d => d.Status == DeviceStatus.Active).ToListAsync();
            return Results.Ok(new
            {
                total = devices.Count,
                online = devices.Count(DevicesApi.IsOnline),
                offline = devices.Count(d => !DevicesApi.IsOnline(d)),
                compliant = devices.Count(d => DevicesApi.IsCompliant(d, violating)),
                nonCompliant = devices.Count(d => !DevicesApi.IsCompliant(d, violating)),
                rooted = devices.Count(d => d.IsRooted == true),
                lostMode = devices.Count(d => d.LostMode),
                openAlerts = await db.Alerts.CountAsync(a => !a.Acknowledged),
                generatedAt = DateTime.UtcNow
            });
        });
    }

    static IResult Unauthorized() =>
        Results.Json(new { error = "Provide a valid API key via the 'Authorization: Bearer <key>' or 'X-Api-Key' header." }, statusCode: 401);

    static object PublicDevice(Device d, ISet<Guid> violating) => new
    {
        d.Id, d.Name, d.Group, d.Tags, d.OwnerName, d.OwnerEmail,
        d.Manufacturer, d.Model, d.Serial, d.Imei, d.AndroidVersion, d.AgentVersion,
        d.BatteryLevel, d.Charging, d.StorageTotal, d.StorageFree,
        online = DevicesApi.IsOnline(d), compliant = DevicesApi.IsCompliant(d, violating),
        d.IsRooted, d.LostMode, d.Latitude, d.Longitude, d.LocationAt,
        policy = d.Policy?.Name, d.LastSeenAt, d.EnrolledAt
    };

    /// <summary>Resolve the request's API key. Returns the key on success (and stamps LastUsedAt,
    /// throttled), or null when missing/invalid/revoked.</summary>
    static async Task<ApiKey?> Authenticate(HttpContext ctx, MdmDb db)
    {
        string? presented = ctx.Request.Headers["X-Api-Key"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(presented))
        {
            var auth = ctx.Request.Headers.Authorization.FirstOrDefault();
            if (auth != null && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                presented = auth["Bearer ".Length..].Trim();
        }
        if (string.IsNullOrWhiteSpace(presented)) return null;

        var hash = Security.Sha256Hex(presented.Trim());
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.KeyHash == hash && k.RevokedAt == null);
        if (key == null) return null;

        // Stamp last-used at most once a minute to avoid a write on every call.
        if (key.LastUsedAt == null || key.LastUsedAt < DateTime.UtcNow.AddMinutes(-1))
        {
            key.LastUsedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        return key;
    }
}
