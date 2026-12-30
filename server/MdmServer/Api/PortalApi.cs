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
/// (including its last known location) and trigger SAFE self-help actions only. The code is the bearer
/// secret — no login. Never exposes destructive commands (no wipe/retire) and never anything covert.
/// </summary>
public static class PortalApi
{
    /// <summary>The only actions a self-service user may trigger. Deliberately excludes anything
    /// destructive or covert.</summary>
    public static readonly HashSet<string> SafeActions = new()
    {
        CommandTypes.Ring, CommandTypes.Locate, CommandTypes.Lock, CommandTypes.LostModeOn, CommandTypes.LostModeOff
    };

    public record PortalLookupRequest(string? Code);
    public record PortalActionRequest(string? Code, string? Type, string? Message, string? Phone);

    const string Actor = "self-service";
    const int MaxMessage = 200, MaxPhone = 25;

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
        }).RequireAuthorization(Permissions.Portal);

        g.MapDelete("/devices/{id:guid}/portal-code", async (Guid id, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (!user.CanAccess(d)) return Results.NotFound();
            d!.PortalCode = null;
            audit.Log("device.portal_code_revoked", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok(new { portalCode = (string?)null });
        }).RequireAuthorization(Permissions.Portal);

        // ---- Public self-service side: no auth, code is the bearer secret ----
        var p = app.MapGroup("/api/portal").RequireRateLimiting("portal");

        p.MapPost("/device", async (PortalLookupRequest req, MdmDb db, SettingsStore settings) =>
        {
            var d = await Find(db, req.Code);
            if (d == null) return Unknown();
            return Results.Ok(await Public(db, settings, d));
        });

        p.MapPost("/action", async (PortalActionRequest req, MdmDb db, Audit audit, Firebase fcm, LiveHub live) =>
        {
            var d = await Find(db, req.Code);
            if (d == null) return Unknown();

            var type = (req.Type ?? "").ToUpperInvariant();
            if (!SafeActions.Contains(type))
                return Bad("That action isn't available here.");

            var payload = new JsonObject();
            if (type == CommandTypes.LostModeOn)
            {
                var message = req.Message?.Trim();
                var phone = req.Phone?.Trim();
                if (message?.Length > MaxMessage) return Bad($"Keep the message under {MaxMessage} characters.");
                if (!string.IsNullOrEmpty(phone) && (phone.Length > MaxPhone || phone.Count(char.IsAsciiDigit) < 5 || phone.Any(c => !char.IsAsciiDigit(c) && !"+-() ".Contains(c))))
                    return Bad("Enter a valid phone number, or leave it empty.");
                if (!string.IsNullOrEmpty(message)) payload["message"] = message;
                if (!string.IsNullOrEmpty(phone)) payload["phone"] = phone;
            }
            if (type == CommandTypes.LostModeOff && !await IsLost(db, d))
                return Bad("This phone isn't marked as lost.");

            // While the phone is offline, tapping again must not queue the same action many times.
            var waiting = type != CommandTypes.LostModeOn && type != CommandTypes.LostModeOff
                && await db.Commands.AnyAsync(c => c.DeviceId == d.Id && c.Type == type && c.Status == CommandStatus.Pending && c.CreatedBy!.StartsWith(Actor));
            if (!waiting)
            {
                var (_, error) = await DevicesApi.CreateCommand(db, d, type, payload, $"{Actor}:{d.Name}");
                if (error != null) return Bad(error);
                audit.Log("device.self_service", d.Name, type, actor: Actor);
                await db.SaveChangesAsync();
                live.Publish("command", new { deviceId = d.Id }, d.Group);
            }
            fcm.WakeInBackground(new[] { d.FcmToken });
            return Results.Ok(new { ok = true, action = type });
        });
    }

    static async Task<Device?> Find(MdmDb db, string? code)
    {
        code = code?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || code.Length is < 6 or > 24) return null;
        return await db.Devices.FirstOrDefaultAsync(d => d.PortalCode == code);
    }

    /// <summary>Lost now, or about to be: the newest lost-mode command still on its way decides.</summary>
    static async Task<bool> IsLost(MdmDb db, Device d)
    {
        var next = await db.Commands
            .Where(c => c.DeviceId == d.Id && (c.Type == CommandTypes.LostModeOn || c.Type == CommandTypes.LostModeOff)
                && (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Sent))
            .OrderByDescending(c => c.Id).Select(c => c.Type).FirstOrDefaultAsync();
        return next == null ? d.LostMode : next == CommandTypes.LostModeOn;
    }

    static async Task<object> Public(MdmDb db, SettingsStore settings, Device d)
    {
        var active = d.Status == DeviceStatus.Active;
        var lost = await IsLost(db, d);
        var since = DateTime.UtcNow.AddDays(-1);
        var last = await db.Commands
            .Where(c => c.DeviceId == d.Id && c.CreatedBy!.StartsWith(Actor) && c.CreatedAt > since)
            .OrderByDescending(c => c.Id).FirstOrDefaultAsync();
        var located = active && d is { Latitude: not null, Longitude: not null };
        return new
        {
            name = d.Name,
            model = string.IsNullOrWhiteSpace(d.Manufacturer) ? d.Model : $"{d.Manufacturer} {d.Model}",
            online = DevicesApi.IsOnline(d),
            lastSeenAt = d.LastSeenAt,
            batteryLevel = d.BatteryLevel,
            charging = d.Charging,
            screenLock = d.IsDeviceSecure,
            lostMode = d.LostMode,
            location = !located ? null : new { latitude = d.Latitude, longitude = d.Longitude, accuracy = d.LocationAccuracy, at = d.LocationAt },
            active,
            actions = !active ? [] : SafeActions.Where(t => t != (lost ? CommandTypes.LostModeOn : CommandTypes.LostModeOff)).ToArray(),
            lastAction = !active || last == null ? null : new
            {
                id = last.Id, type = last.Type, status = last.Status,
                createdAt = last.CreatedAt, sentAt = last.SentAt, completedAt = last.CompletedAt,
                error = last.Status == CommandStatus.Failed ? last.Result : null
            },
            // Only shown after a valid code, so the IT team's details are not open to the whole internet.
            itContact = new
            {
                name = await settings.Get(SettingKeys.ItContactName),
                phone = await settings.Get(SettingKeys.ItContactPhone),
                email = await settings.Get(SettingKeys.ItContactEmail)
            }
        };
    }

    static IResult Bad(string error) => Results.Json(new { error }, statusCode: 400);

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
