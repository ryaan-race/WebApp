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

    static object ToDto(Policy p, int deviceCount, Func<PolicySettings, PolicySettings>? hide = null) => new
    {
        p.Id, p.Name, p.Description, p.Version, p.IsDefault, p.UpdatedAt, Settings = hide == null ? Parse(p) : hide(Parse(p)), DeviceCount = deviceCount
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

        // Wi-Fi passwords and the app PIN are for people who may edit policies. Everyone else sees only that one is set.
        static PolicySettings Hide(PolicySettings s, System.Security.Claims.ClaimsPrincipal user)
        {
            if (user.Can(Permissions.PoliciesManage)) return s;
            if (!string.IsNullOrEmpty(s.AgentPasscode)) s.AgentPasscode = "••••••";
            foreach (var w in s.WifiNetworks) if (!string.IsNullOrEmpty(w.Password)) w.Password = "••••••";
            return s;
        }

        g.MapGet("/", async (MdmDb db, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var counts = await db.Devices.Where(d => d.PolicyId != null && d.Status == DeviceStatus.Active)
                .GroupBy(d => d.PolicyId).Select(x => new { x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Key!.Value, x => x.Count);
            return (await db.Policies.OrderBy(p => p.Name).ToListAsync()).Select(p => ToDto(p, counts.GetValueOrDefault(p.Id), s => Hide(s, user)));
        }).RequireAuthorization(Permissions.Policies);

        g.MapGet("/defaults", () => new PolicySettings()).RequireAuthorization(Permissions.Policies);

        g.MapGet("/{id:int}", async (int id, MdmDb db, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var p = await db.Policies.FindAsync(id);
            if (p == null) return Results.NotFound();
            return Results.Ok(ToDto(p, await db.Devices.CountAsync(d => d.PolicyId == id), s => Hide(s, user)));
        }).RequireAuthorization(Permissions.Policies);

        g.MapPost("/", async (PolicyRequest req, MdmDb db, Audit audit, System.Security.Claims.ClaimsPrincipal user) =>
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
            Snapshot(db, p, "Created", user.UserName());
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(p, 0));
        }).RequireAuthorization(Permissions.PoliciesManage);

        g.MapPut("/{id:int}", async (int id, PolicyRequest req, MdmDb db, Audit audit, Firebase fcm, LiveHub live, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var p = await db.Policies.FindAsync(id);
            if (p == null) return Results.NotFound();
            var error = Validate(req);
            if (error != null) return Results.BadRequest(new { error });
            var before = Parse(p);
            if (req.IsDefault && !p.IsDefault) await db.Policies.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDefault, false));
            p.Name = req.Name.Trim();
            p.Description = req.Description;
            p.IsDefault = req.IsDefault;
            p.SettingsJson = JsonSerializer.Serialize(req.Settings, Json);
            p.Version++;
            p.UpdatedAt = DateTime.UtcNow;
            audit.Log("policy.updated", p.Name, $"version {p.Version}");
            await db.SaveChangesAsync();
            Snapshot(db, p, SummarizeChange(before, req.Settings), user.UserName());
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

        // History of saved versions, newest first.
        g.MapGet("/{id:int}/versions", async (int id, MdmDb db) =>
        {
            if (await db.Policies.FindAsync(id) == null) return Results.NotFound();
            var rows = await db.PolicyVersions.Where(v => v.PolicyId == id)
                .OrderByDescending(v => v.Version).Take(100)
                .Select(v => new { v.Id, v.Version, v.Name, v.Summary, v.ChangedBy, v.At }).ToListAsync();
            return Results.Ok(rows);
        }).RequireAuthorization(Permissions.Policies);

        // The full settings of one saved version, for viewing or comparing.
        g.MapGet("/{id:int}/versions/{version:int}", async (int id, int version, MdmDb db, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var v = await db.PolicyVersions.FirstOrDefaultAsync(x => x.PolicyId == id && x.Version == version);
            return v == null ? Results.NotFound() : Results.Ok(new { v.Version, v.Name, v.At, v.ChangedBy, Settings = Hide(JsonSerializer.Deserialize<PolicySettings>(v.SettingsJson, Json) ?? new(), user) });
        }).RequireAuthorization(Permissions.Policies);

        // Restore an older version: writes its settings back as a new current version.
        g.MapPost("/{id:int}/restore/{version:int}", async (int id, int version, MdmDb db, Audit audit, Firebase fcm, LiveHub live, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var p = await db.Policies.FindAsync(id);
            if (p == null) return Results.NotFound();
            var v = await db.PolicyVersions.FirstOrDefaultAsync(x => x.PolicyId == id && x.Version == version);
            if (v == null) return Results.NotFound();
            p.SettingsJson = v.SettingsJson;
            p.Version++;
            p.UpdatedAt = DateTime.UtcNow;
            audit.Log("policy.restored", p.Name, $"from version {version}");
            await db.SaveChangesAsync();
            Snapshot(db, p, $"Restored version {version}", user.UserName());
            await db.SaveChangesAsync();
            var tokens = await db.Devices.Where(d => d.Status == DeviceStatus.Active && (d.PolicyId == id || (d.PolicyId == null && p.IsDefault)))
                .Select(d => d.FcmToken).ToListAsync();
            fcm.WakeInBackground(tokens);
            live.Publish("policy", new { id });
            return Results.Ok(ToDto(p, await db.Devices.CountAsync(d => d.PolicyId == id)));
        }).RequireAuthorization(Permissions.PoliciesManage);

        // Make a copy of a policy (not the default flag, no devices attached).
        g.MapPost("/{id:int}/duplicate", async (int id, MdmDb db, Audit audit, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var src = await db.Policies.FindAsync(id);
            if (src == null) return Results.NotFound();
            var name = $"{src.Name} (copy)";
            for (var i = 2; await db.Policies.AnyAsync(p => p.Name == name); i++) name = $"{src.Name} (copy {i})";
            var p = new Policy { Name = name, Description = src.Description, IsDefault = false, SettingsJson = src.SettingsJson };
            db.Policies.Add(p);
            audit.Log("policy.duplicated", name, $"from {src.Name}");
            await db.SaveChangesAsync();
            Snapshot(db, p, $"Copied from \"{src.Name}\"", user.UserName());
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(p, 0));
        }).RequireAuthorization(Permissions.PoliciesManage);
    }

    /// <summary>Records the policy's current settings as a history row.</summary>
    static void Snapshot(MdmDb db, Policy p, string? summary, string? by) =>
        db.PolicyVersions.Add(new PolicyVersion { PolicyId = p.Id, Version = p.Version, Name = p.Name, SettingsJson = p.SettingsJson, Summary = summary, ChangedBy = by });

    /// <summary>A short human summary of which settings changed between two versions.</summary>
    static string SummarizeChange(PolicySettings a, PolicySettings b)
    {
        var changed = typeof(PolicySettings).GetProperties()
            .Where(pi => JsonSerializer.Serialize(pi.GetValue(a), Json) != JsonSerializer.Serialize(pi.GetValue(b), Json))
            .Select(pi => System.Text.RegularExpressions.Regex.Replace(pi.Name, "(?<=.)([A-Z])", " $1").ToLowerInvariant())
            .ToList();
        if (changed.Count == 0) return "No setting changes";
        var shown = string.Join(", ", changed.Take(3));
        return changed.Count > 3 ? $"{shown} and {changed.Count - 3} more" : shown;
    }
}
