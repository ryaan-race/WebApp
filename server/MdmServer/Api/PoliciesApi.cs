using System.Text.Json;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class PoliciesApi
{
    public record PolicyRequest(string Name, string? Description, PolicySettings Settings, bool IsDefault);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static PolicySettings Parse(Policy p) =>
        JsonSerializer.Deserialize<PolicySettings>(p.SettingsJson, Json) ?? new PolicySettings();

    static object ToDto(Policy p, int deviceCount) => new
    {
        p.Id, p.Name, p.Description, p.Version, p.IsDefault, p.UpdatedAt, Settings = Parse(p), DeviceCount = deviceCount
    };

    static string? Validate(PolicyRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name)) return "Name is required.";
        var s = req.Settings;
        if (s == null) return "Settings are required.";
        if (s.PasswordComplexity is not ("none" or "low" or "medium" or "high")) return "Invalid password complexity.";
        if (s.MinPasswordLength is < 0 or > 16) return "Minimum password length must be 0 to 16.";
        if (s.MaxFailedPasswordsForWipe is < 0 or > 100) return "Failed attempts before wipe must be 0 to 100.";
        if (s.CheckInIntervalSeconds is < 15 or > 3600) return "Check-in interval must be 15 to 3600 seconds.";
        if (s.LocationIntervalMinutes is < 1 or > 1440) return "Location interval must be 1 to 1440 minutes.";
        if (s.SystemUpdatePolicy is not ("default" or "automatic" or "windowed" or "postpone")) return "Invalid system update policy.";
        if (s.WifiNetworks.Any(w => string.IsNullOrWhiteSpace(w.Ssid))) return "Every Wi-Fi network needs an SSID.";
        if (s.KioskPackage == AgentInfo.PackageName || s.KioskPackages.Contains(AgentInfo.PackageName))
            return "The kiosk app cannot be the MDM agent.";
        if (s.WebFilterMode is not ("off" or "allowlist" or "blocklist")) return "Invalid web filter mode.";
        if (s.WebFilterMode != "off" && !s.WebFilterUrls.Any(u => !string.IsNullOrWhiteSpace(u)))
            return "Add at least one URL for the web filter, or set it to off.";
        return null;
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/policies").RequireAuthorization();

        g.MapGet("/", async (MdmDb db) =>
        {
            var counts = await db.Devices.Where(d => d.PolicyId != null && d.Status == DeviceStatus.Active)
                .GroupBy(d => d.PolicyId).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key!.Value, x => x.Count);
            return (await db.Policies.OrderBy(p => p.Name).ToListAsync()).Select(p => ToDto(p, counts.GetValueOrDefault(p.Id)));
        }).RequireAuthorization(Permissions.Policies);

        g.MapGet("/defaults", () => new PolicySettings()).RequireAuthorization(Permissions.Policies);

        g.MapGet("/{id:int}", async (int id, MdmDb db) =>
        {
            var p = await db.Policies.FindAsync(id);
            if (p == null) return Results.NotFound();
            return Results.Ok(ToDto(p, await db.Devices.CountAsync(d => d.PolicyId == id)));
        }).RequireAuthorization(Permissions.Policies);

        g.MapPost("/", async (PolicyRequest req, MdmDb db, Audit audit) =>
        {
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            if (req.IsDefault) await db.Policies.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDefault, false));
            var p = new Policy
            {
                Name = req.Name.Trim(), Description = req.Description, IsDefault = req.IsDefault,
                SettingsJson = JsonSerializer.Serialize(req.Settings, Json)
            };
            db.Policies.Add(p);
            audit.Log("policy.created", p.Name);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(p, 0));
        }).RequireAuthorization(Permissions.PoliciesManage);

        g.MapPut("/{id:int}", async (int id, PolicyRequest req, MdmDb db, Audit audit, Firebase fcm, LiveHub live) =>
        {
            var p = await db.Policies.FindAsync(id);
            if (p == null) return Results.NotFound();
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            if (req.IsDefault && !p.IsDefault) await db.Policies.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDefault, false));
            p.Name = req.Name.Trim();
            p.Description = req.Description;
            p.IsDefault = req.IsDefault;
            p.SettingsJson = JsonSerializer.Serialize(req.Settings, Json);
            p.Version++;
            p.UpdatedAt = DateTime.UtcNow;
            audit.Log("policy.updated", p.Name, $"version {p.Version}");
            await db.SaveChangesAsync();
            // Wake devices on this policy so they apply it now rather than at their next check-in.
            var tokens = await db.Devices.Where(d => d.Status == DeviceStatus.Active && (d.PolicyId == id || (d.PolicyId == null && p.IsDefault)))
                .Select(d => d.FcmToken).ToListAsync();
            fcm.WakeInBackground(tokens);
            live.Publish("policy", new { id });
            return Results.Ok(ToDto(p, await db.Devices.CountAsync(d => d.PolicyId == id)));
        }).RequireAuthorization(Permissions.PoliciesManage);

        g.MapDelete("/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var p = await db.Policies.FindAsync(id);
            if (p == null) return Results.NotFound();
            if (await db.Devices.AnyAsync(d => d.PolicyId == id && d.Status == DeviceStatus.Active))
                return Results.BadRequest(new { error = "Move the devices on this policy to another policy first." });
            db.Policies.Remove(p);
            audit.Log("policy.deleted", p.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.PoliciesManage);
    }
}
