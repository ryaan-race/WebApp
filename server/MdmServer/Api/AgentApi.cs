using System.Text.Json;
using System.Text.Json.Nodes;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>Endpoints called by the Android agent. Authenticated with the per-device bearer token issued at enrollment.</summary>
public static class AgentApi
{
    public record DeviceInfo(string? Manufacturer, string? Model, string? Serial, string? Imei, string? AndroidVersion,
        int SdkInt, string? SecurityPatch, string? AgentVersion, string? ManagementMode, string? SuggestedName);

    public record EnrollRequest(string EnrollmentToken, DeviceInfo Device);
    public record EnrollCheck(string? Serial);

    public record AppInfo(string PackageName, string? Label, string? VersionName, long VersionCode, bool System, bool Hidden);

    public record LocationInfo(double Latitude, double Longitude, double? Accuracy, long? TimeMillis);

    public record AppUsageInfo(string Day, string PackageName, string? Label, long ForegroundSeconds, long? LastUsedMillis);

    public record DataUsageInfo(string Day, long MobileBytes, long WifiBytes);

    public record CommandResult(long Id, string Status, string? Message);

    public record CheckInRequest(
        DeviceInfo? Device,
        int? BatteryLevel, bool? Charging, double? BatteryTemperatureC, int? BatteryVoltageMv, string? BatteryHealth,
        long? StorageTotal, long? StorageFree, long? RamTotal,
        string? WifiSsid, string? IpAddress, string? NetworkType, bool? IsDeviceSecure, bool? IsEncrypted,
        string? KioskPackage, int AppliedPolicyVersion, string? PolicyError,
        List<AppInfo>? InstalledApps, LocationInfo? Location, List<CommandResult>? Results,
        bool? IsRooted = null, string? RootReason = null, string? SimInfo = null, string? SimFingerprint = null,
        string? FcmToken = null, bool? LostMode = null, List<AppUsageInfo>? AppUsage = null,
        List<DataUsageInfo>? DataUsage = null);

    /// <summary>A phone may only download what was sent to it, so a stolen phone cannot copy the whole library.</summary>
    static async Task<bool> WasSent(MdmDb db, Device device, string type, string field, int id) =>
        (await db.Commands.Where(c => c.DeviceId == device.Id && c.Type == type && c.PayloadJson != null).Select(c => c.PayloadJson!).ToListAsync())
            .Any(p => JsonNode.Parse(p)?[field] is JsonValue v && v.TryGetValue<int>(out var sent) && sent == id);

    static async Task<Device?> Authenticate(HttpContext ctx, MdmDb db)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var hash = Security.Sha256Hex(header["Bearer ".Length..].Trim());
        var device = await db.Devices.Include(d => d.Policy).FirstOrDefaultAsync(d => d.TokenHash == hash);
        return device is { Status: DeviceStatus.Active } ? device : null;
    }

    /// <summary>
    /// A phone reports "erasing" just before it erases itself. If it still checks in minutes later the erase
    /// failed, so manage it again instead of locking it out while the console says it was erased.
    /// </summary>
    static async Task<Device?> SurvivedWipe(HttpContext ctx, MdmDb db, Alerts alerts)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var hash = Security.Sha256Hex(header["Bearer ".Length..].Trim());
        var device = await db.Devices.Include(d => d.Policy).FirstOrDefaultAsync(d => d.TokenHash == hash && d.Status == DeviceStatus.Wiped);
        if (device == null) return null;
        var wipedAt = await db.Commands.Where(c => c.DeviceId == device.Id && c.Type == CommandTypes.Wipe && c.Status == CommandStatus.Succeeded)
            .MaxAsync(c => c.CompletedAt);
        if (wipedAt > DateTime.UtcNow.AddMinutes(-3)) return null;
        device.Status = DeviceStatus.Active;
        await alerts.Raise("critical", "Factory reset did not happen", "The phone confirmed the reset but is still running and connected. Send the reset again.", device);
        return device;
    }

    public static void Map(WebApplication app)
    {
        // Public download used by Android's setup wizard during QR provisioning.
        app.MapGet("/agent/agent.apk", (StoragePaths paths) =>
            File.Exists(paths.AgentApk)
                ? Results.File(paths.AgentApk, "application/vnd.android.package-archive", "agent.apk")
                : Results.NotFound());

        var g = app.MapGroup("/api/agent");

        g.MapPost("/enroll", async (EnrollRequest req, MdmDb db, Audit audit, Alerts alerts, LiveHub live) =>
        {
            var token = await db.EnrollmentTokens.FirstOrDefaultAsync(t => t.Token == req.EnrollmentToken);
            if (token == null || !EnrollmentApi.IsUsable(token))
                return Results.Json(new { error = "Enrollment token is invalid or expired." }, statusCode: 403);

            var deviceToken = Security.NewToken();
            var info = req.Device;
            var policyId = token.PolicyId ?? (await db.Policies.FirstOrDefaultAsync(p => p.IsDefault))?.Id;

            // Re-enrolling the same phone (same serial) replaces its old record instead of duplicating it.
            Device? device = null;
            if (!string.IsNullOrEmpty(info.Serial) && info.Serial != "unknown")
                device = await db.Devices.Where(d => d.Serial == info.Serial).OrderByDescending(d => d.LastSeenAt).FirstOrDefaultAsync();
            // The serial is only what the caller says it is. A phone that was just erased can't have checked in
            // during the last few minutes, so if this one did, keep it connected and add a separate record.
            // (A phone that has not checked in since enrolling is only repeating a request whose answer got lost.)
            var now = DateTime.UtcNow;
            var clash = device is { Status: DeviceStatus.Active } && device.LastSeenAt > device.EnrolledAt && device.LastSeenAt > now.AddMinutes(-5);
            var known = clash ? device!.Name : null;
            if (device == null || clash)
            {
                device = new Device();
                db.Devices.Add(device);
            }
            else
            {
                known = device.Name;
                PortalApi.Revoke(device, audit, "enrolled again", "agent");
                await db.Commands.Where(c => c.DeviceId == device.Id && (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Sent))
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CommandStatus.Cancelled));
            }

            device.Name = !string.IsNullOrWhiteSpace(device.Name) ? device.Name
                : !string.IsNullOrWhiteSpace(info.SuggestedName) ? info.SuggestedName!
                : $"{info.Manufacturer} {info.Model}".Trim();
            device.TokenHash = Security.Sha256Hex(deviceToken);
            device.Status = DeviceStatus.Active;
            device.Group = token.Group ?? device.Group;
            device.PolicyId = policyId;
            device.AppliedPolicyVersion = 0;
            device.EnrolledAt = now;
            device.LastSeenAt = now;
            ApplyInfo(device, info);
            token.Uses++;
            device.SimBaseline = null;
            device.LostMode = false;
            audit.Log("device.enrolled", device.Name, $"token '{token.Name}', serial {info.Serial}", actor: "agent");
            if (clash)
                await alerts.Raise("warning", "Same serial number enrolled twice",
                    $"Serial {info.Serial} already belongs to \"{known}\", which is still connected. A separate record was added with enrollment code '{token.Name}'. If you did not enroll this phone, delete the new record and revoke the code.", device);
            else if (known != null)
                await alerts.Raise("warning", "Phone enrolled again",
                    $"It took over the record of \"{known}\" with enrollment code '{token.Name}'. If nobody reset this phone, revoke the code.", device);
            else
                await alerts.Raise("info", "Device enrolled", $"Enrollment code '{token.Name}'", device);
            await db.SaveChangesAsync();
            live.Publish("device", new { id = device.Id }, device.Group);
            return Results.Ok(new { deviceId = device.Id, deviceToken, deviceName = device.Name });
        }).RequireRateLimiting("agent");

        // The Windows enrollment tool asks this: does the code still work, and has this phone arrived?
        g.MapPost("/enroll-check", async (EnrollCheck req, HttpContext ctx, MdmDb db) =>
        {
            var auth = ctx.Request.Headers.Authorization.ToString();
            var code = auth.StartsWith("Bearer ") ? auth[7..] : "";
            var token = code == "" ? null : await db.EnrollmentTokens.FirstOrDefaultAsync(t => t.Token == code);
            if (token == null || token.Revoked || token.ExpiresAt < DateTime.UtcNow)
                return Results.Json(new { error = "Enrollment token is invalid or expired." }, statusCode: 403);
            var phone = string.IsNullOrWhiteSpace(req.Serial) || req.Serial == "unknown" ? null
                : await db.Devices.Where(d => d.Serial == req.Serial && d.Status == DeviceStatus.Active).OrderByDescending(d => d.EnrolledAt).FirstOrDefaultAsync();
            var apk = (await db.Settings.FindAsync(SettingKeys.AgentApkSha256))?.Value;
            return Results.Ok(new
            {
                usable = EnrollmentApi.IsUsable(token),
                left = token.MaxUses - token.Uses,
                managed = phone != null,
                enrolledAt = phone?.EnrolledAt,
                agentSha256 = apk == null ? null : Convert.ToHexString(System.Buffers.Text.Base64Url.DecodeFromChars(apk))
            });
        }).RequireRateLimiting("agent");

        g.MapPost("/checkin", async (CheckInRequest req, HttpContext ctx, MdmDb db, Audit audit, Alerts alerts, ComplianceEngine compliance, Firebase firebase, LiveHub live, Geofencing geofencing, StoragePaths paths) =>
        {
            var device = await Authenticate(ctx, db) ?? await SurvivedWipe(ctx, db, alerts);
            if (device == null) return Results.Unauthorized();

            if (req.Device != null) ApplyInfo(device, req.Device);
            device.LastSeenAt = DateTime.UtcNow;
            device.BatteryLevel = req.BatteryLevel ?? device.BatteryLevel;
            device.Charging = req.Charging ?? device.Charging;
            device.BatteryTemperatureC = req.BatteryTemperatureC ?? device.BatteryTemperatureC;
            device.BatteryVoltageMv = req.BatteryVoltageMv ?? device.BatteryVoltageMv;
            device.BatteryHealth = req.BatteryHealth ?? device.BatteryHealth;
            // Keep a battery history point, but at most one every ~10 minutes to bound storage.
            if (req.BatteryLevel.HasValue)
            {
                var lastSample = await db.BatterySamples.Where(s => s.DeviceId == device.Id)
                    .OrderByDescending(s => s.At).Select(s => s.At).FirstOrDefaultAsync();
                if (lastSample == default || DateTime.UtcNow - lastSample > TimeSpan.FromMinutes(10))
                    db.BatterySamples.Add(new BatterySample
                    {
                        DeviceId = device.Id, Level = req.BatteryLevel, Charging = req.Charging,
                        TemperatureC = req.BatteryTemperatureC, VoltageMv = req.BatteryVoltageMv, Health = req.BatteryHealth
                    });
            }
            await alerts.LowBatteryCheck(device);
            device.StorageTotal = req.StorageTotal ?? device.StorageTotal;
            device.StorageFree = req.StorageFree ?? device.StorageFree;
            device.RamTotal = req.RamTotal ?? device.RamTotal;
            device.WifiSsid = req.WifiSsid;
            device.IpAddress = req.IpAddress ?? ctx.Connection.RemoteIpAddress?.ToString();
            device.NetworkType = req.NetworkType;
            device.IsDeviceSecure = req.IsDeviceSecure ?? device.IsDeviceSecure;
            device.IsEncrypted = req.IsEncrypted ?? device.IsEncrypted;
            device.KioskPackage = string.IsNullOrEmpty(req.KioskPackage) ? null : req.KioskPackage;
            device.AppliedPolicyVersion = req.AppliedPolicyVersion;
            device.PolicyError = string.IsNullOrWhiteSpace(req.PolicyError) ? null : req.PolicyError;
            if (req.IsRooted.HasValue) { device.IsRooted = req.IsRooted; device.RootReason = req.RootReason; }
            if (req.SimFingerprint != null)
            {
                device.SimFingerprint = req.SimFingerprint;
                device.SimInfo = req.SimInfo;
                device.SimBaseline ??= req.SimFingerprint;
                // The usual SIM is back: protect again if the same other SIM is ever inserted a second time.
                if (device.SimFingerprint == device.SimBaseline) device.TheftProtectedSim = null;
            }
            if (!string.IsNullOrEmpty(req.FcmToken) && req.FcmToken != device.FcmToken)
            {
                device.FcmToken = req.FcmToken;
                device.FcmTokenAt = DateTime.UtcNow;
            }
            if (req.LostMode.HasValue && req.LostMode != device.LostMode)
            {
                device.LostMode = req.LostMode.Value;
                device.LostModeSince = device.LostMode ? device.LostModeSince ?? DateTime.UtcNow : null;
            }
            if (req.InstalledApps != null)
            {
                req.InstalledApps.RemoveAll(a => a?.PackageName == null);
                // First inventory after enrollment is the baseline; don't log every pre-installed app as "installed".
                if (device.InstalledAppsJson != null)
                    RecordAppChanges(db, device, req.InstalledApps);
                device.InstalledAppsJson = JsonSerializer.Serialize(req.InstalledApps.OrderBy(a => a.Label ?? a.PackageName), PoliciesApi.Json);
            }
            if (req.Location != null)
            {
                var at = PhoneTime(req.Location.TimeMillis) ?? DateTime.UtcNow;
                if (device.LocationAt == null || at > device.LocationAt)
                {
                    device.Latitude = req.Location.Latitude;
                    device.Longitude = req.Location.Longitude;
                    device.LocationAccuracy = req.Location.Accuracy;
                    device.LocationAt = at;
                    db.Locations.Add(new LocationPoint
                    {
                        DeviceId = device.Id, Latitude = req.Location.Latitude, Longitude = req.Location.Longitude,
                        Accuracy = req.Location.Accuracy, At = at
                    });
                    await geofencing.Evaluate(device, req.Location.Latitude, req.Location.Longitude, at);
                }
            }

            if (req.AppUsage is { Count: > 0 }) await ApplyUsage(db, device, req.AppUsage);
            if (req.DataUsage is { Count: > 0 }) await ApplyDataUsage(db, device, req.DataUsage);

            if (req.Results != null) await ApplyResults(db, audit, device, req.Results);

            // The phone's app restarts while it updates itself, so its own "Installed" report can get lost. The version
            // it reports is the proof; without this the update would be sent again after ten minutes.
            var updates = await db.Commands.Where(c => c.DeviceId == device.Id && c.Type == CommandTypes.InstallApp
                && (c.Status == CommandStatus.Pending || c.Status == CommandStatus.Sent)
                && c.PayloadJson != null && c.PayloadJson.Contains("\"agentUpdate\"")).ToListAsync();
            if (updates.Count > 0 && AdminApi.AgentVersionKey(device.AgentVersion) is > 0 and var have
                && have >= AdminApi.AgentVersionKey((await db.Settings.FindAsync(SettingKeys.AgentApkVersion))?.Value))
            {
                foreach (var c in updates)
                {
                    c.Status = CommandStatus.Succeeded;
                    c.Result = $"Installed {device.AgentVersion}";
                    c.CompletedAt = DateTime.UtcNow;
                }
                await db.SaveChangesAsync();
            }

            // Commands to deliver: new ones, plus ones sent >10 min ago without a result (lost in transit).
            var resendBefore = DateTime.UtcNow.AddMinutes(-10);
            var pending = await db.Commands
                .Where(c => c.DeviceId == device.Id &&
                            (c.Status == CommandStatus.Pending || (c.Status == CommandStatus.Sent && c.SentAt < resendBefore)))
                .OrderBy(c => c.Id).Take(20).ToListAsync();
            var baseUrl = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.PathBase}";
            var commands = new JsonArray();
            foreach (var c in pending)
            {
                var payload = c.PayloadJson == null ? new JsonObject() : JsonNode.Parse(c.PayloadJson)!.AsObject();
                if (c.Type == CommandTypes.InstallApp && payload["appId"] is { } idNode)
                {
                    var a = await db.Apps.FindAsync(idNode.GetValue<int>());
                    if (a == null)
                    {
                        c.Status = CommandStatus.Failed;
                        c.Result = "App was removed from the catalog.";
                        c.CompletedAt = DateTime.UtcNow;
                        continue;
                    }
                    payload["packageName"] = a.PackageName;
                    payload["url"] = $"{baseUrl}/api/agent/apps/{a.Id}/download";
                    payload["sha256"] = a.Sha256;
                }
                if (c.Type == CommandTypes.InstallApp && payload["agentUpdate"] != null)
                {
                    // Always the build the console holds now, even if a newer one was uploaded since.
                    if (!System.IO.File.Exists(paths.AgentApk))
                    {
                        c.Status = CommandStatus.Failed;
                        c.Result = "No agent app is uploaded.";
                        c.CompletedAt = DateTime.UtcNow;
                        continue;
                    }
                    payload["url"] = $"{baseUrl}/agent/agent.apk";
                    // Stored as base64url for enrollment; the install command compares hex.
                    if ((await db.Settings.FindAsync(SettingKeys.AgentApkSha256))?.Value is { } apkHash)
                        payload["sha256"] = Convert.ToHexString(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(apkHash)).ToLowerInvariant();
                }
                if (c.Type == CommandTypes.PushFile && payload["fileId"] is { } fileNode)
                {
                    var f = await db.Files.FindAsync(fileNode.GetValue<int>());
                    if (f == null)
                    {
                        c.Status = CommandStatus.Failed;
                        c.Result = "File was removed from the content library.";
                        c.CompletedAt = DateTime.UtcNow;
                        continue;
                    }
                    payload["name"] = f.Name;
                    payload["fileName"] = ContentApi.DownloadName(f);
                    payload["contentType"] = f.ContentType;
                    payload["url"] = $"{baseUrl}/api/agent/content/{f.Id}/download";
                    payload["sha256"] = f.Sha256;
                }
                c.Status = CommandStatus.Sent;
                c.SentAt = DateTime.UtcNow;
                commands.Add(new JsonObject { ["id"] = c.Id, ["type"] = c.Type, ["payload"] = payload });
            }

            var policy = device.Policy ?? await db.Policies.FirstOrDefaultAsync(p => p.IsDefault);
            var settings = policy == null ? new PolicySettings() : PoliciesApi.Parse(policy);
            device.CheckInIntervalSeconds = settings.CheckInIntervalSeconds;
            var requiredApps = await db.Apps.Where(a => settings.RequiredAppIds.Contains(a.Id)).ToListAsync();

            // Theft protection (Feature 2): a swapped SIM is a strong theft signal. When the policy turns
            // this on, the phone is automatically locked, put in lost mode and asked to report its location,
            // and a critical alert is raised — once per new SIM, so it doesn't repeat every check-in.
            if (settings.TheftProtection
                && device.SimBaseline != null && device.SimFingerprint != null
                && device.SimBaseline != device.SimFingerprint
                && device.TheftProtectedSim != device.SimFingerprint)
            {
                device.TheftProtectedSim = device.SimFingerprint;
                await DevicesApi.CreateCommand(db, device, CommandTypes.LostModeOn,
                    new JsonObject { ["message"] = "This device may be lost or stolen. Please return it.", ["reason"] = "theft-protection" }, "theft-protection");
                await DevicesApi.CreateCommand(db, device, CommandTypes.Locate, new JsonObject(), "theft-protection");
                await alerts.Raise("critical", "Possible theft: SIM changed",
                    $"{device.Name} reported a new SIM ({device.SimInfo ?? "unknown"}). It has been locked and put in lost mode, and is reporting its location.", device);
            }

            await compliance.Evaluate(device);
            await db.SaveChangesAsync();
            live.Publish("device", new { id = device.Id }, device.Group);
            var fb = firebase.GetClientConfig();

            // Feature 12: shared work contacts pushed to every managed phone's address book.
            var workContacts = await db.WorkContacts.OrderBy(c => c.Sort).ThenBy(c => c.Name)
                .Select(c => new { c.Name, c.Phone, c.Email, c.Title }).ToListAsync();

            // OTA self-update: tell the agent the checksum + version of the APK the console holds.
            // The agent downloads it only when the checksum changes, and installs only if its
            // versionCode is newer than what is running (so this can never downgrade a device).
            var apkSha = (await db.Settings.FindAsync(SettingKeys.AgentApkSha256))?.Value;
            var apkVer = (await db.Settings.FindAsync(SettingKeys.AgentApkVersion))?.Value;
            // Staged rollout (Feature 7): while a new APK is "staged", only the chosen test devices are
            // offered the update; the rest wait until an admin releases it to all. "all" offers it to every device.
            var rolloutStage = (await db.Settings.FindAsync(SettingKeys.AgentRolloutStage))?.Value;
            var offerUpdate = rolloutStage != "staged"
                || ((await db.Settings.FindAsync(SettingKeys.AgentRolloutTestDeviceIds))?.Value ?? "")
                       .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                       .Contains(device.Id.ToString());
            var agentUpdate = (apkSha != null && offerUpdate && System.IO.File.Exists(paths.AgentApk))
                ? new { url = $"{baseUrl}/agent/agent.apk", sha256 = apkSha, version = apkVer }
                : null;

            return Results.Ok(new
            {
                serverTime = DateTime.UtcNow,
                deviceName = device.Name,
                organizationName = (await db.Settings.FindAsync(SettingKeys.OrganizationName))?.Value,
                firebase = fb == null ? null : new { fb.ProjectId, fb.AppId, fb.ApiKey, fb.SenderId },
                agentUpdate,
                policy = new
                {
                    id = policy?.Id,
                    name = policy?.Name,
                    version = policy?.Version ?? 0,
                    settings,
                    requiredApps = requiredApps.Select(a => new
                    {
                        a.Id, a.PackageName, a.VersionCode, a.Sha256,
                        url = $"{baseUrl}/api/agent/apps/{a.Id}/download"
                    })
                },
                workContacts,
                commands
            });
        }).RequireRateLimiting("agent");

        g.MapPost("/results", async (List<CommandResult> results, HttpContext ctx, MdmDb db, Audit audit, LiveHub live) =>
        {
            var device = await Authenticate(ctx, db);
            if (device == null) return Results.Unauthorized();
            await ApplyResults(db, audit, device, results);
            await db.SaveChangesAsync();
            live.Publish("command", new { deviceId = device.Id }, device.Group);
            return Results.Ok();
        });

        // Live remote-screen frame uploaded by the agent while a transparent capture session is running.
        // The phone shows Android's recording indicator throughout; frames are kept in memory only.
        g.MapPost("/screen", async (HttpContext ctx, MdmDb db, ScreenStream screen) =>
        {
            var device = await Authenticate(ctx, db);
            if (device == null) return Results.Unauthorized();
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms);
            if (ms.Length == 0 || ms.Length > 4 * 1024 * 1024) return Results.BadRequest();
            // The console polls the frame directly; no live-event fan-out (it would redraw the page per frame).
            screen.Put(device.Id, ms.ToArray());
            return Results.Ok();
        }).RequireRateLimiting("screen").MaxBody(BodyLimits.Image);

        g.MapGet("/apps/{id:int}/download", async (int id, HttpContext ctx, MdmDb db, StoragePaths paths) =>
        {
            if (await Authenticate(ctx, db) is not { } device) return Results.Unauthorized();
            if (!(device.Policy != null && PoliciesApi.Parse(device.Policy).RequiredAppIds.Contains(id)) && !await WasSent(db, device, CommandTypes.InstallApp, "appId", id)) return Results.NotFound();
            var a = await db.Apps.FindAsync(id);
            return a == null || !File.Exists(Path.Combine(paths.Apps, a.FileName))
                ? Results.NotFound()
                : Results.File(Path.Combine(paths.Apps, a.FileName), "application/vnd.android.package-archive", enableRangeProcessing: true);
        });

        // A content-library file the agent delivers to the device (saved to Downloads, user notified).
        g.MapGet("/content/{id:int}/download", async (int id, HttpContext ctx, MdmDb db, StoragePaths paths) =>
        {
            if (await Authenticate(ctx, db) is not { } device) return Results.Unauthorized();
            if (!await WasSent(db, device, CommandTypes.PushFile, "fileId", id)) return Results.NotFound();
            var f = await db.Files.FindAsync(id);
            return f == null || !File.Exists(Path.Combine(paths.Files, f.FileName))
                ? Results.NotFound()
                : Results.File(Path.Combine(paths.Files, f.FileName), f.ContentType, enableRangeProcessing: true);
        });

        // Read receipt: the device user tapped "Acknowledge" on a message that required it.
        g.MapPost("/ack", async (AckRequest req, HttpContext ctx, MdmDb db, LiveHub live) =>
        {
            var device = await Authenticate(ctx, db);
            if (device == null) return Results.Unauthorized();
            var c = await db.Commands.FirstOrDefaultAsync(x => x.Id == req.Id && x.DeviceId == device.Id);
            if (c == null) return Results.NotFound();
            if (c.AcknowledgedAt == null)
            {
                c.AcknowledgedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
                live.Publish("command", new { deviceId = device.Id }, device.Group);
            }
            return Results.Ok();
        });

        // Feature 14: the device user pressed the SOS button in the agent app. Raise a critical alert
        // (which fans out to the configured webhook/email) and record the device's location if sent.
        g.MapPost("/sos", async (SosRequest req, HttpContext ctx, MdmDb db, Alerts alerts, LiveHub live, Geofencing geofencing) =>
        {
            var device = await Authenticate(ctx, db);
            if (device == null) return Results.Unauthorized();
            if (req.Location != null)
            {
                var at = DateTime.UtcNow;
                device.Latitude = req.Location.Latitude;
                device.Longitude = req.Location.Longitude;
                device.LocationAccuracy = req.Location.Accuracy;
                device.LocationAt = at;
                db.Locations.Add(new LocationPoint { DeviceId = device.Id, Latitude = req.Location.Latitude, Longitude = req.Location.Longitude, Accuracy = req.Location.Accuracy, At = at });
            }
            var where = req.Location != null ? $" Location: {req.Location.Latitude:0.00000}, {req.Location.Longitude:0.00000}." : " No location available.";
            var note = string.IsNullOrWhiteSpace(req.Message) ? "" : $" \u201C{req.Message.Trim()}\u201D";
            await alerts.Raise("critical", "SOS from a device",
                $"{(string.IsNullOrEmpty(device.OwnerName) ? device.Name : device.OwnerName)} pressed the SOS button on {device.Name}.{note}{where}", device);
            await db.SaveChangesAsync();
            live.Publish("device", new { id = device.Id }, device.Group);
            return Results.Ok();
        }).RequireRateLimiting("sos");

        // Feature 6: the device user asked for help from the agent app. Record the request and raise a
        // warning alert so IT sees it. Never carries message content — just a short category and optional note.
        g.MapPost("/help", async (HelpBody req, HttpContext ctx, MdmDb db, Alerts alerts, LiveHub live) =>
        {
            var device = await Authenticate(ctx, db);
            if (device == null) return Results.Unauthorized();
            var category = string.IsNullOrWhiteSpace(req.Category) ? "Help request" : req.Category.Trim();
            if (category.Length > 120) category = category[..120];
            var message = string.IsNullOrWhiteSpace(req.Message) ? null : req.Message.Trim();
            if (message is { Length: > 1000 }) message = message[..1000];
            db.HelpRequests.Add(new HelpRequest
            {
                DeviceId = device.Id, Category = category, Message = message,
                DeviceName = device.Name, OwnerName = device.OwnerName, Group = device.Group
            });
            var who = string.IsNullOrEmpty(device.OwnerName) ? device.Name : device.OwnerName;
            var note = message == null ? "" : $" \u201C{message}\u201D";
            await alerts.Raise("warning", "Help requested", $"{who} asked for help from {device.Name}: {category}.{note}", device);
            await db.SaveChangesAsync();
            live.Publish("help", new { deviceId = device.Id }, device.Group);
            return Results.Ok();
        }).RequireRateLimiting("agent");

        // Lightweight provisioning breadcrumb. The agent hits this (fire-and-forget) at each setup
        // step so the server access log shows exactly how far QR enrollment got, even if the agent
        // later crashes. Anonymous and side-effect-free; the query string carries the detail.
        g.MapGet("/beacon", (string? step, string? token, ILoggerFactory lf) =>
        {
            // Log only a short prefix of the enrollment token, never the whole secret, so server
            // logs can't be mined for live enrollment tokens.
            var tokenHint = string.IsNullOrEmpty(token) ? null : (token.Length <= 6 ? "***" : token[..6] + "…");
            lf.CreateLogger("Provisioning").LogInformation("beacon step={Step} token={Token}", new string((step ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-').Take(40).ToArray()), tokenHint);
            return Results.NoContent();
        }).RequireRateLimiting("agent");
    }

    public record AckRequest(long Id);
    public record SosRequest(LocationInfo? Location, string? Message);
    public record HelpBody(string? Category, string? Message);

    /// <summary>Upserts the device's daily per-app foreground time. Each entry is the running total for that day, so we overwrite.</summary>
    static async Task ApplyUsage(MdmDb db, Device device, List<AppUsageInfo> usage)
    {
        usage.RemoveAll(u => u?.Day == null || u.PackageName == null);
        var days = usage.Select(u => u.Day).Distinct().ToList();
        var existing = await db.AppUsage
            .Where(x => x.DeviceId == device.Id && days.Contains(x.Day))
            .ToDictionaryAsync(x => (x.Day, x.PackageName));
        foreach (var u in usage)
        {
            if (string.IsNullOrWhiteSpace(u.Day) || string.IsNullOrWhiteSpace(u.PackageName) || u.ForegroundSeconds <= 0) continue;
            var lastUsed = PhoneTime(u.LastUsedMillis);
            if (existing.TryGetValue((u.Day, u.PackageName), out var row))
            {
                row.ForegroundSeconds = u.ForegroundSeconds;
                row.Label = u.Label ?? row.Label;
                row.LastUsedAt = lastUsed ?? row.LastUsedAt;
                row.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                db.AppUsage.Add(new AppUsageDay
                {
                    DeviceId = device.Id, Day = u.Day, PackageName = u.PackageName,
                    Label = u.Label, ForegroundSeconds = u.ForegroundSeconds, LastUsedAt = lastUsed
                });
            }
        }
    }

    /// <summary>Upserts the device's daily mobile/Wi-Fi data totals (Feature 3). Each entry is the running total for that day.</summary>
    static async Task ApplyDataUsage(MdmDb db, Device device, List<DataUsageInfo> usage)
    {
        usage.RemoveAll(u => u?.Day == null);
        var days = usage.Select(u => u.Day).Distinct().ToList();
        var existing = await db.DataUsage
            .Where(x => x.DeviceId == device.Id && days.Contains(x.Day))
            .ToDictionaryAsync(x => x.Day);
        foreach (var u in usage)
        {
            if (string.IsNullOrWhiteSpace(u.Day) || (u.MobileBytes <= 0 && u.WifiBytes <= 0)) continue;
            if (existing.TryGetValue(u.Day, out var row))
            {
                row.MobileBytes = u.MobileBytes;
                row.WifiBytes = u.WifiBytes;
                row.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                db.DataUsage.Add(new DataUsageDay { DeviceId = device.Id, Day = u.Day, MobileBytes = u.MobileBytes, WifiBytes = u.WifiBytes });
            }
        }
    }

    /// <summary>A time sent by a phone. A phone whose clock runs ahead must not block newer positions, so the future becomes now.</summary>
    static DateTime? PhoneTime(long? millis) =>
        millis is not > 0 ? null
        : millis > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() ? DateTime.UtcNow
        : DateTimeOffset.FromUnixTimeMilliseconds(millis.Value).UtcDateTime;

    static async Task ApplyResults(MdmDb db, Audit audit, Device device, List<CommandResult> results)
    {
        foreach (var r in results.Where(r => r != null))
        {
            var c = await db.Commands.FirstOrDefaultAsync(x => x.Id == r.Id && x.DeviceId == device.Id);
            if (c == null || c.Status is CommandStatus.Succeeded or CommandStatus.Failed or CommandStatus.Cancelled) continue;
            c.Status = r.Status == CommandStatus.Succeeded ? CommandStatus.Succeeded : CommandStatus.Failed;
            c.Result = r.Message;
            c.CompletedAt = DateTime.UtcNow;
            if (c.Status == CommandStatus.Succeeded && c.Type is CommandTypes.Wipe or CommandTypes.Retire)
            {
                device.Status = c.Type == CommandTypes.Wipe ? DeviceStatus.Wiped : DeviceStatus.Retired;
                PortalApi.Revoke(device, audit, c.Type == CommandTypes.Wipe ? "phone erased" : "management removed", "agent");
            }
            if (c.Status == CommandStatus.Succeeded && c.Type == CommandTypes.LostModeOn)
            {
                var p = c.PayloadJson == null ? null : JsonNode.Parse(c.PayloadJson);
                device.LostMode = true;
                device.LostModeSince = DateTime.UtcNow;
                device.LostModeMessage = (string?)p?["message"];
                device.LostModePhone = (string?)p?["phone"];
            }
            if (c.Status == CommandStatus.Succeeded && c.Type == CommandTypes.LostModeOff)
            {
                device.LostMode = false;
                device.LostModeSince = null;
            }
            if (c.Status == CommandStatus.Failed)
                audit.Log("command.failed", device.Name, $"{c.Type}: {r.Message}", actor: "agent");
        }
    }

    /// <summary>Compares the new app inventory against the stored one and logs install / uninstall / update events.</summary>
    static void RecordAppChanges(MdmDb db, Device device, List<AppInfo> current)
    {
        Dictionary<string, AppInfo> old;
        try
        {
            old = (JsonSerializer.Deserialize<List<AppInfo>>(device.InstalledAppsJson!, PoliciesApi.Json) ?? new())
                .GroupBy(a => a.PackageName).ToDictionary(g => g.Key, g => g.First());
        }
        catch { return; }
        var now = current.GroupBy(a => a.PackageName).ToDictionary(g => g.Key, g => g.First());

        void Add(string type, AppInfo a) => db.AppEvents.Add(new AppEvent
        {
            DeviceId = device.Id, Type = type, PackageName = a.PackageName, Label = a.Label,
            VersionName = a.VersionName, VersionCode = a.VersionCode, System = a.System
        });

        foreach (var (pkg, a) in now)
        {
            if (!old.TryGetValue(pkg, out var before)) Add(AppEventTypes.Installed, a);
            else if (before.VersionCode != a.VersionCode) Add(AppEventTypes.Updated, a);
        }
        foreach (var (pkg, a) in old)
            if (!now.ContainsKey(pkg)) Add(AppEventTypes.Uninstalled, a);
    }

    static void ApplyInfo(Device d, DeviceInfo i)
    {
        d.Manufacturer = i.Manufacturer ?? d.Manufacturer;
        d.Model = i.Model ?? d.Model;
        d.Serial = i.Serial ?? d.Serial;
        d.Imei = i.Imei ?? d.Imei;
        d.AndroidVersion = i.AndroidVersion ?? d.AndroidVersion;
        if (i.SdkInt > 0) d.SdkInt = i.SdkInt;
        d.SecurityPatch = i.SecurityPatch ?? d.SecurityPatch;
        d.AgentVersion = i.AgentVersion ?? d.AgentVersion;
        d.ManagementMode = i.ManagementMode ?? d.ManagementMode;
    }
}
