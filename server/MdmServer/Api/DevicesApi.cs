using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class DevicesApi
{
    public record UpdateDeviceRequest(string? Name, string? Group, string? Notes, int? PolicyId, bool ClearPolicy = false);
    public record CommandRequest(string Type, JsonObject? Payload);
    public record BulkCommandRequest(List<Guid> DeviceIds, string Type, JsonObject? Payload);

    public static bool IsOnline(Device d) =>
        d.LastSeenAt.HasValue &&
        d.LastSeenAt.Value > DateTime.UtcNow.AddSeconds(-Math.Max(180, d.CheckInIntervalSeconds * 3));

    public static bool IsCompliant(Device d) =>
        d.PolicyError == null && (d.Policy == null || d.AppliedPolicyVersion >= d.Policy.Version);

    public static object ToSummary(Device d) => new
    {
        d.Id, d.Name, d.Group, d.Status, d.Manufacturer, d.Model, d.Serial, d.AndroidVersion,
        d.BatteryLevel, d.Charging, d.StorageTotal, d.StorageFree, d.LastSeenAt, d.EnrolledAt,
        d.PolicyId, PolicyName = d.Policy?.Name, d.KioskPackage, d.AgentVersion,
        Online = IsOnline(d), Compliant = IsCompliant(d), d.Latitude, d.Longitude
    };

    public static object ToDetail(Device d) => new
    {
        d.Id, d.Name, d.Group, d.Notes, d.Status, d.Manufacturer, d.Model, d.Serial, d.Imei, d.AndroidVersion,
        d.SdkInt, d.SecurityPatch, d.AgentVersion, d.ManagementMode, d.BatteryLevel, d.Charging, d.StorageTotal,
        d.StorageFree, d.RamTotal, d.WifiSsid, d.IpAddress, d.NetworkType, d.IsDeviceSecure, d.IsEncrypted,
        d.Latitude, d.Longitude, d.LocationAccuracy, d.LocationAt, d.KioskPackage, d.PolicyId,
        PolicyName = d.Policy?.Name, PolicyVersion = d.Policy?.Version, d.AppliedPolicyVersion, d.PolicyError,
        d.CheckInIntervalSeconds, d.EnrolledAt, d.LastSeenAt, Online = IsOnline(d), Compliant = IsCompliant(d),
        InstalledApps = string.IsNullOrEmpty(d.InstalledAppsJson) ? null : JsonNode.Parse(d.InstalledAppsJson)
    };

    public static object ToDto(Command c) => new
    {
        c.Id, c.DeviceId, c.Type,
        Payload = c.PayloadJson == null ? null : JsonNode.Parse(c.PayloadJson),
        c.Status, c.Result, c.CreatedBy, c.CreatedAt, c.SentAt, c.CompletedAt
    };

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapGet("/dashboard/summary", async (MdmDb db) =>
        {
            var devices = await db.Devices.Include(d => d.Policy).Where(d => d.Status == DeviceStatus.Active).ToListAsync();
            var since = DateTime.UtcNow.AddHours(-24);
            return new
            {
                total = devices.Count,
                online = devices.Count(IsOnline),
                offline = devices.Count(d => !IsOnline(d)),
                nonCompliant = devices.Count(d => !IsCompliant(d)),
                lowBattery = devices.Count(d => d.BatteryLevel is < 20 && d.Charging != true),
                lowStorage = devices.Count(d => d.StorageTotal > 0 && d.StorageFree * 10 < d.StorageTotal),
                kiosk = devices.Count(d => !string.IsNullOrEmpty(d.KioskPackage)),
                pendingCommands = await db.Commands.CountAsync(c => c.Status == CommandStatus.Pending || c.Status == CommandStatus.Sent),
                commandsLast24h = await db.Commands.CountAsync(c => c.CreatedAt > since),
                enrolledLast24h = devices.Count(d => d.EnrolledAt > since),
                byAndroidVersion = devices.GroupBy(d => d.AndroidVersion ?? "Unknown")
                    .Select(x => new { version = x.Key, count = x.Count() }).OrderByDescending(x => x.count),
                byModel = devices.GroupBy(d => $"{d.Manufacturer} {d.Model}".Trim())
                    .Select(x => new { model = x.Key == "" ? "Unknown" : x.Key, count = x.Count() })
                    .OrderByDescending(x => x.count).Take(8),
                recentActivity = await db.Audit.OrderByDescending(a => a.Id).Take(10).ToListAsync()
            };
        });

        g.MapGet("/devices", async (MdmDb db, string? search, string? status, string? group) =>
        {
            var q = db.Devices.Include(d => d.Policy).AsQueryable();
            q = status == "retired"
                ? q.Where(d => d.Status != DeviceStatus.Active)
                : q.Where(d => d.Status == DeviceStatus.Active);
            if (!string.IsNullOrWhiteSpace(group)) q = q.Where(d => d.Group == group);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLower();
                q = q.Where(d => d.Name.ToLower().Contains(s) || (d.Serial ?? "").ToLower().Contains(s) ||
                                 (d.Imei ?? "").Contains(s) || (d.Model ?? "").ToLower().Contains(s) ||
                                 (d.Group ?? "").ToLower().Contains(s));
            }
            var list = await q.OrderBy(d => d.Name).ToListAsync();
            if (status == "online") list = list.Where(IsOnline).ToList();
            if (status == "offline") list = list.Where(d => !IsOnline(d)).ToList();
            if (status == "noncompliant") list = list.Where(d => !IsCompliant(d)).ToList();
            return list.Select(ToSummary);
        });

        g.MapGet("/devices/groups", async (MdmDb db) =>
            await db.Devices.Where(d => d.Group != null && d.Group != "").Select(d => d.Group!).Distinct().OrderBy(x => x).ToListAsync());

        g.MapGet("/devices/{id:guid}", async (Guid id, MdmDb db) =>
        {
            var d = await db.Devices.Include(x => x.Policy).FirstOrDefaultAsync(x => x.Id == id);
            return d == null ? Results.NotFound() : Results.Ok(ToDetail(d));
        });

        g.MapPatch("/devices/{id:guid}", async (Guid id, UpdateDeviceRequest req, MdmDb db, Audit audit) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (d == null) return Results.NotFound();
            if (req.Name != null) d.Name = req.Name.Trim();
            if (req.Group != null) d.Group = req.Group.Trim() == "" ? null : req.Group.Trim();
            if (req.Notes != null) d.Notes = req.Notes;
            if (req.ClearPolicy) d.PolicyId = null;
            else if (req.PolicyId.HasValue)
            {
                if (await db.Policies.FindAsync(req.PolicyId.Value) == null) return Results.BadRequest(new { error = "Unknown policy." });
                d.PolicyId = req.PolicyId;
            }
            audit.Log("device.updated", d.Name, JsonSerializer.Serialize(req));
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        // Removes the record only. Use the RETIRE or WIPE command to act on the phone itself.
        g.MapDelete("/devices/{id:guid}", async (Guid id, MdmDb db, Audit audit) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (d == null) return Results.NotFound();
            await db.Commands.Where(c => c.DeviceId == id).ExecuteDeleteAsync();
            await db.Locations.Where(c => c.DeviceId == id).ExecuteDeleteAsync();
            db.Devices.Remove(d);
            audit.Log("device.deleted", d.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapGet("/devices/{id:guid}/commands", async (Guid id, MdmDb db) =>
            (await db.Commands.Where(c => c.DeviceId == id).OrderByDescending(c => c.Id).Take(100).ToListAsync()).Select(ToDto));

        g.MapGet("/devices/{id:guid}/locations", async (Guid id, MdmDb db, int? hours) =>
        {
            var since = DateTime.UtcNow.AddHours(-(hours ?? 24));
            return await db.Locations.Where(l => l.DeviceId == id && l.At > since).OrderByDescending(l => l.At).Take(500).ToListAsync();
        });

        g.MapPost("/devices/{id:guid}/commands", async (Guid id, CommandRequest req, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            var d = await db.Devices.FindAsync(id);
            if (d == null) return Results.NotFound();
            var (cmd, error) = await CreateCommand(db, d, req.Type, req.Payload, user.UserName());
            if (error != null) return Results.BadRequest(new { error });
            audit.Log($"command.{req.Type.ToLowerInvariant()}", d.Name, Redact(req.Payload));
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(cmd!));
        }).RequireAuthorization(Roles.Admin);

        g.MapPost("/commands/bulk", async (BulkCommandRequest req, MdmDb db, Audit audit, ClaimsPrincipal user) =>
        {
            if (CommandTypes.Destructive.Contains(req.Type))
                return Results.BadRequest(new { error = "Wipe and retire must be sent one device at a time." });
            var devices = await db.Devices.Where(d => req.DeviceIds.Contains(d.Id)).ToListAsync();
            foreach (var d in devices)
            {
                var (_, error) = await CreateCommand(db, d, req.Type, req.Payload, user.UserName());
                if (error != null) return Results.BadRequest(new { error });
            }
            audit.Log($"command.bulk.{req.Type.ToLowerInvariant()}", $"{devices.Count} devices", Redact(req.Payload));
            await db.SaveChangesAsync();
            return Results.Ok(new { queued = devices.Count });
        }).RequireAuthorization(Roles.Admin);

        g.MapPost("/commands/{id:long}/cancel", async (long id, MdmDb db, Audit audit) =>
        {
            var c = await db.Commands.FindAsync(id);
            if (c == null) return Results.NotFound();
            if (c.Status != CommandStatus.Pending && c.Status != CommandStatus.Sent)
                return Results.BadRequest(new { error = "Only pending commands can be cancelled." });
            c.Status = CommandStatus.Cancelled;
            c.CompletedAt = DateTime.UtcNow;
            audit.Log("command.cancelled", c.Type, $"command {c.Id}");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);
    }

    private static string? Redact(JsonObject? payload)
    {
        if (payload == null) return null;
        var copy = JsonNode.Parse(payload.ToJsonString())!.AsObject();
        if (copy.ContainsKey("password")) copy["password"] = "***";
        return copy.ToJsonString();
    }

    public static async Task<(Command?, string?)> CreateCommand(MdmDb db, Device d, string type, JsonObject? payload, string actor)
    {
        type = (type ?? "").ToUpperInvariant();
        if (!CommandTypes.All.Contains(type)) return (null, $"Unknown command '{type}'.");
        if (d.Status != DeviceStatus.Active) return (null, "Device is not active.");
        payload ??= new JsonObject();

        string? Str(string key) => payload.TryGetPropertyValue(key, out var v) ? v?.GetValue<string>() : null;

        switch (type)
        {
            case CommandTypes.ResetPassword:
                var pw = Str("password") ?? "";
                if (pw.Length is > 0 and < 4) return (null, "Password must be at least 4 characters, or empty to remove it.");
                break;
            case CommandTypes.Message:
                if (string.IsNullOrWhiteSpace(Str("text"))) return (null, "Message text is required.");
                break;
            case CommandTypes.InstallApp:
                var appId = payload.TryGetPropertyValue("appId", out var a) ? a?.GetValue<int>() : null;
                if (appId == null || await db.Apps.FindAsync(appId.Value) == null) return (null, "Pick an app from the catalog.");
                break;
            case CommandTypes.UninstallApp:
            case CommandTypes.HideApp:
            case CommandTypes.UnhideApp:
            case CommandTypes.ClearAppData:
            case CommandTypes.KioskOn:
                if (string.IsNullOrWhiteSpace(Str("packageName"))) return (null, "Package name is required.");
                if (Str("packageName") == AgentInfo.PackageName && type != CommandTypes.ClearAppData)
                    return (null, "That is the MDM agent itself.");
                break;
        }

        var cmd = new Command
        {
            DeviceId = d.Id,
            Type = type,
            PayloadJson = payload.Count == 0 ? null : payload.ToJsonString(),
            CreatedBy = actor
        };
        db.Commands.Add(cmd);
        return (cmd, null);
    }
}
