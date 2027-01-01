using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;
using QRCoder;

namespace MdmServer.Api;

public static class EnrollmentApi
{
    public record TokenRequest(string Name, int? PolicyId, string? Group, int? MaxUses, int? ExpiresInDays,
        string? WifiSsid, string? WifiPassword, string? WifiSecurity);

    static object ToDto(EnrollmentToken t) => new
    {
        t.Id, t.Name, t.Token, t.PolicyId, t.Group, t.WifiSsid, HasWifiPassword = !string.IsNullOrEmpty(t.WifiPassword),
        t.WifiSecurity, t.MaxUses, t.Uses, t.ExpiresAt, t.CreatedAt, t.Revoked, Usable = IsUsable(t)
    };

    public static bool IsUsable(EnrollmentToken t) =>
        !t.Revoked && (t.ExpiresAt == null || t.ExpiresAt > DateTime.UtcNow) && (t.MaxUses == null || t.Uses < t.MaxUses);

    /// <summary>
    /// The JSON Android's setup wizard reads from the QR code (tap the welcome screen 6 times, then scan).
    /// It downloads the agent APK, verifies its checksum, makes it Device Owner and hands it the admin extras.
    /// </summary>
    public static async Task<JsonObject?> ProvisioningPayload(EnrollmentToken t, HttpContext ctx, SettingsStore settings, IConfiguration config)
    {
        var sigChecksum = await settings.Get(SettingKeys.AgentApkSignatureChecksum);
        var fileChecksum = await settings.Get(SettingKeys.AgentApkSha256);
        if (sigChecksum == null && fileChecksum == null) return null;
        var baseUrl = await ctx.BaseUrl(settings, config);
        var json = new JsonObject
        {
            ["android.app.extra.PROVISIONING_DEVICE_ADMIN_COMPONENT_NAME"] = AgentInfo.AdminComponent,
            ["android.app.extra.PROVISIONING_DEVICE_ADMIN_PACKAGE_DOWNLOAD_LOCATION"] = $"{baseUrl}/agent/agent.apk",
            ["android.app.extra.PROVISIONING_LEAVE_ALL_SYSTEM_APPS_ENABLED"] = true,
            ["android.app.extra.PROVISIONING_SKIP_ENCRYPTION"] = false,
            ["android.app.extra.PROVISIONING_ADMIN_EXTRAS_BUNDLE"] = new JsonObject
            {
                ["server_url"] = baseUrl,
                ["enrollment_token"] = t.Token
            }
        };
        // Prefer the signing-certificate checksum (robust on modern Android / v2/v3-only APKs).
        // Only fall back to the deprecated file-hash checksum if we couldn't read the cert.
        if (sigChecksum != null)
            json["android.app.extra.PROVISIONING_DEVICE_ADMIN_SIGNATURE_CHECKSUM"] = sigChecksum;
        else
            json["android.app.extra.PROVISIONING_DEVICE_ADMIN_PACKAGE_CHECKSUM"] = fileChecksum;
        if (!string.IsNullOrEmpty(t.WifiSsid))
        {
            json["android.app.extra.PROVISIONING_WIFI_SSID"] = t.WifiSsid;
            json["android.app.extra.PROVISIONING_WIFI_SECURITY_TYPE"] = t.WifiSecurity ?? "WPA";
            if (!string.IsNullOrEmpty(t.WifiPassword)) json["android.app.extra.PROVISIONING_WIFI_PASSWORD"] = t.WifiPassword;
        }
        return json;
    }

    /// <summary>
    /// "Enroll phones.cmd" for Windows: deploy/enroll-phones.cmd with the address and code filled in.
    /// Null if the address or code holds anything but plain characters, because both end up inside a program.
    /// </summary>
    public static byte[]? EnrollTool(string baseUrl, string code)
    {
        if (!Regex.IsMatch(baseUrl, @"^https?://[A-Za-z0-9.\-]+(:\d+)?(/[A-Za-z0-9._\-/]*)?\z") || !Regex.IsMatch(code, @"^[A-Za-z0-9_\-]+\z")) return null;
        var script = BackupService.ReadResource("deploy.enroll-phones.cmd")!.Replace("__SERVER__", baseUrl).Replace("__CODE__", code);
        return Encoding.ASCII.GetBytes(script.ReplaceLineEndings("\r\n"));
    }

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/enrollment").RequireAuthorization();

        g.MapGet("/tokens", async (MdmDb db) =>
            (await db.EnrollmentTokens.OrderByDescending(t => t.Id).ToListAsync()).Select(ToDto)).RequireAuthorization(Permissions.Enrollment);

        g.MapPost("/tokens", async (TokenRequest req, MdmDb db, Audit audit) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest(new { error = "Name is required." });
            if (req.PolicyId.HasValue && await db.Policies.FindAsync(req.PolicyId.Value) == null)
                return Results.BadRequest(new { error = "Unknown policy." });
            var t = new EnrollmentToken
            {
                Name = req.Name.Trim(), Token = Security.NewToken(18), PolicyId = req.PolicyId,
                Group = string.IsNullOrWhiteSpace(req.Group) ? null : req.Group.Trim(),
                MaxUses = req.MaxUses is > 0 ? req.MaxUses : null,
                ExpiresAt = req.ExpiresInDays is > 0 ? DateTime.UtcNow.AddDays(req.ExpiresInDays.Value) : null,
                WifiSsid = string.IsNullOrWhiteSpace(req.WifiSsid) ? null : req.WifiSsid.Trim(),
                WifiPassword = string.IsNullOrEmpty(req.WifiPassword) ? null : req.WifiPassword,
                WifiSecurity = req.WifiSecurity is "WPA" or "WEP" or "NONE" ? req.WifiSecurity : "WPA"
            };
            db.EnrollmentTokens.Add(t);
            audit.Log("enrollment.token_created", t.Name);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(t));
        }).RequireAuthorization(Permissions.EnrollmentManage);

        g.MapPost("/tokens/{id:int}/revoke", async (int id, MdmDb db, Audit audit) =>
        {
            var t = await db.EnrollmentTokens.FindAsync(id);
            if (t == null) return Results.NotFound();
            t.Revoked = true;
            audit.Log("enrollment.token_revoked", t.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.EnrollmentManage);

        g.MapDelete("/tokens/{id:int}", async (int id, MdmDb db, Audit audit) =>
        {
            var t = await db.EnrollmentTokens.FindAsync(id);
            if (t == null) return Results.NotFound();
            db.EnrollmentTokens.Remove(t);
            audit.Log("enrollment.token_deleted", t.Name);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Permissions.EnrollmentManage);

        g.MapGet("/tokens/{id:int}/provisioning", async (int id, MdmDb db, HttpContext ctx, SettingsStore settings, IConfiguration config) =>
        {
            var t = await db.EnrollmentTokens.FindAsync(id);
            if (t == null) return Results.NotFound();
            var payload = await ProvisioningPayload(t, ctx, settings, config);
            return payload == null
                ? Results.BadRequest(new { error = "Upload the agent APK in Settings first." })
                : Results.Text(payload.ToJsonString(new() { WriteIndented = true }), "application/json");
        }).RequireAuthorization(Permissions.Enrollment);

        g.MapGet("/tokens/{id:int}/windows-tool", async (int id, MdmDb db, HttpContext ctx, SettingsStore settings, IConfiguration config, Audit audit) =>
        {
            var t = await db.EnrollmentTokens.FindAsync(id);
            if (t == null) return Results.NotFound();
            if (!IsUsable(t)) return Results.BadRequest(new { error = "This code no longer works. Create a new one." });
            if (await settings.Get(SettingKeys.AgentApkSha256) == null) return Results.BadRequest(new { error = "Upload the agent APK in Settings first." });
            var file = EnrollTool(await ctx.BaseUrl(settings, config), t.Token);
            if (file == null) return Results.BadRequest(new { error = "The public server URL in Settings is not a plain web address. Correct it first." });
            audit.Log("enrollment.tool_downloaded", t.Name);
            await db.SaveChangesAsync();
            return Results.File(file, "application/octet-stream", "Enroll phones.cmd");
        }).RequireAuthorization(Permissions.Enrollment);

        g.MapGet("/tokens/{id:int}/qr.png", async (int id, MdmDb db, HttpContext ctx, SettingsStore settings, IConfiguration config) =>
        {
            var t = await db.EnrollmentTokens.FindAsync(id);
            if (t == null) return Results.NotFound();
            var payload = await ProvisioningPayload(t, ctx, settings, config);
            if (payload == null) return Results.BadRequest(new { error = "Upload the agent APK in Settings first." });
            using var gen = new QRCodeGenerator();
            using var data = gen.CreateQrCode(payload.ToJsonString(), QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(data).GetGraphic(8);
            return Results.File(png, "image/png");
        }).RequireAuthorization(Permissions.Enrollment);
    }
}
