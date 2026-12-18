using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>
/// End-user self-service portal. An admin/helpdesk issues a per-device code; the holder of the
/// device (e.g. someone who lost their phone) uses it on the public portal to look the device up
/// and trigger SAFE self-help actions only. The code is the bearer secret — no login. Never exposes
/// destructive commands (no wipe/retire) and never anything covert.
/// </summary>
public static class PortalApi
{
    /// <summary>The only actions a self-service user may trigger. Deliberately excludes anything
    /// destructive or covert.</summary>
    public static readonly HashSet<string> SafeActions = new()
    {
        CommandTypes.Ring, CommandTypes.Locate, CommandTypes.Lock, CommandTypes.LostModeOn
    };

    public record PortalLookupRequest(string? Code);
    public record PortalActionRequest(string? Code, string? Type, string? Message);

    public static void Map(WebApplication app)
    {
        // ---- Admin side: manage a device's portal code ----
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapPost("/devices/{id:guid}/portal-code", async (Guid id, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            d!.PortalCode = NewCode();
            audit.Log("device.portal_code_issued", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok(new { portalCode = d.PortalCode });
        }).RequireAuthorization(DevicesApi.OperatorPolicy);

        g.MapDelete("/devices/{id:guid}/portal-code", async (Guid id, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            d!.PortalCode = null;
            audit.Log("device.portal_code_revoked", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok(new { portalCode = (string?)null });
        }).RequireAuthorization(DevicesApi.OperatorPolicy);

        // ---- Public self-service side: no auth, code is the bearer secret ----
        var p = app.MapGroup("/api/portal").RequireRateLimiting("portal");

        p.MapPost("/device", async (PortalLookupRequest req, MdmDb db) =>
        {
            var d = await Find(db, req.Code);
            if (d == null) return Unknown();
            return Results.Ok(Public(d));
        });

        p.MapPost("/action", async (PortalActionRequest req, MdmDb db, Audit audit, Firebase fcm, LiveHub live) =>
        {
            var d = await Find(db, req.Code);
            if (d == null) return Unknown();

            var type = (req.Type ?? "").ToUpperInvariant();
            if (!SafeActions.Contains(type))
                return Results.Json(new { error = "That action isn't available here." }, statusCode: 400);

            var payload = new JsonObject();
            if (type == CommandTypes.LostModeOn && !string.IsNullOrWhiteSpace(req.Message))
                payload["message"] = req.Message!.Trim();

            var (cmd, error) = await DevicesApi.CreateCommand(db, d, type, payload, $"self-service:{d.Name}");
            if (error != null) return Results.Json(new { error }, statusCode: 400);

            audit.Log("device.self_service", d.Name, type, actor: "self-service");
            await db.SaveChangesAsync();
            fcm.WakeInBackground(new[] { d.FcmToken });
            live.Publish("command", new { deviceId = d.Id }, d.Group);
            return Results.Ok(new { ok = true, action = type });
        });
    }

    static async Task<Device?> Find(MdmDb db, string? code)
    {
        code = code?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || code.Length is < 6 or > 24) return null;
        return await db.Devices.FirstOrDefaultAsync(d => d.PortalCode == code);
    }

    static object Public(Device d) => new
    {
        name = d.Name,
        model = string.IsNullOrWhiteSpace(d.Manufacturer) ? d.Model : $"{d.Manufacturer} {d.Model}",
        online = DevicesApi.IsOnline(d),
        lastSeenAt = d.LastSeenAt,
        batteryLevel = d.BatteryLevel,
        lostMode = d.LostMode,
        hasLocation = d is { Latitude: not null, Longitude: not null },
        active = d.Status == DeviceStatus.Active,
        actions = d.Status == DeviceStatus.Active ? SafeActions.ToArray() : Array.Empty<string>()
    };

    static IResult Unknown() => Results.Json(new { error = "We couldn't find a device for that code." }, statusCode: 404);

    /// <summary>8-char human-friendly code, no easily-confused characters.</summary>
    static string NewCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O/1/I
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        return string.Create(8, bytes.ToArray(), (span, b) =>
        {
            for (var i = 0; i < 8; i++) span[i] = alphabet[b[i] % alphabet.Length];
        });
    }
}
