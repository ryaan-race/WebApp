using System.Globalization;
using System.Security.Claims;
using System.Text;
using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

public static class ReportsApi
{
    public record ReportEmailSettings(bool Enabled, string? To, string? Frequency, int? Hour, int? Dow);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/reports").RequireAuthorization();

        // ---- Scheduled emailed fleet report (admin-only) ----
        g.MapGet("/email", async (SettingsStore s) => Results.Ok(new
        {
            enabled = await s.Get(SettingKeys.ReportEmailEnabled) == "1",
            to = await s.Get(SettingKeys.ReportEmailTo) ?? await s.Get(SettingKeys.SmtpTo),
            frequency = await s.Get(SettingKeys.ReportEmailFrequency) ?? "weekly",
            hour = int.TryParse(await s.Get(SettingKeys.ReportEmailHour), out var h) ? h : 8,
            dow = int.TryParse(await s.Get(SettingKeys.ReportEmailDow), out var d) ? d : 1,
            lastSentAt = await s.Get(SettingKeys.ReportEmailLastAt),
            smtpConfigured = !string.IsNullOrWhiteSpace(await s.Get(SettingKeys.SmtpHost))
                             && !string.IsNullOrWhiteSpace(await s.Get(SettingKeys.SmtpFrom)),
        })).RequireAuthorization(Roles.Admin);

        g.MapPut("/email", async (ReportEmailSettings req, SettingsStore s, Audit audit, MdmDb db) =>
        {
            var freq = (req.Frequency ?? "weekly").ToLowerInvariant();
            if (freq != "daily" && freq != "weekly") freq = "weekly";
            if (Emails.Error(req.To, many: true) is { } mailError) return Results.BadRequest(new { error = mailError });
            await s.Set(SettingKeys.ReportEmailEnabled, req.Enabled ? "1" : "0");
            await s.Set(SettingKeys.ReportEmailTo, string.IsNullOrWhiteSpace(req.To) ? null : req.To.Trim());
            await s.Set(SettingKeys.ReportEmailFrequency, freq);
            await s.Set(SettingKeys.ReportEmailHour, Math.Clamp(req.Hour ?? 8, 0, 23).ToString());
            await s.Set(SettingKeys.ReportEmailDow, Math.Clamp(req.Dow ?? 1, 0, 6).ToString());
            audit.Log("report_email.settings", null, req.Enabled ? $"on, {freq}" : "off");
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Roles.Admin);

        g.MapGet("/email/preview", async (ReportEmailSender sender) =>
            Results.Content(await sender.PreviewHtml(), "text/html")).RequireAuthorization(Roles.Admin);

        g.MapPost("/email/test", async (ReportEmailSender sender, Audit audit, MdmDb db) =>
        {
            var (ok, error) = await sender.SendNow();
            audit.Log("report_email.test", null, ok ? "sent" : error);
            await db.SaveChangesAsync();
            return ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error });
        }).RequireAuthorization(Roles.Admin);

        // Summary counts for the Reports page tiles.
        g.MapGet("/summary", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var violating = await DevicesApi.Violating(db);
            var devices = await db.Devices.Filter(user).Where(d => d.Status == DeviceStatus.Active).Include(d => d.Policy).ToListAsync();
            var ids = devices.Select(d => d.Id).ToHashSet();
            var scoped = Scope.Groups(user) != null;
            var openAlerts = await db.Alerts.Where(a => !a.Acknowledged).ToListAsync();
            return new
            {
                total = devices.Count,
                online = devices.Count(DevicesApi.IsOnline),
                compliant = devices.Count(d => DevicesApi.IsCompliant(d, violating)),
                nonCompliant = devices.Count(d => !DevicesApi.IsCompliant(d, violating)),
                rooted = devices.Count(d => d.IsRooted == true),
                lost = devices.Count(d => d.LostMode),
                openAlerts = openAlerts.Count(a => !scoped || (a.DeviceId != null && ids.Contains(a.DeviceId.Value))),
                groups = devices.Where(d => d.Group != null).GroupBy(d => d.Group)
                    .Select(x => new { group = x.Key, count = x.Count() }).OrderByDescending(x => x.count),
                androidVersions = devices.Where(d => d.AndroidVersion != null).GroupBy(d => d.AndroidVersion)
                    .Select(x => new { version = x.Key, count = x.Count() }).OrderByDescending(x => x.count),
                generatedAt = DateTime.UtcNow
            };
        }).RequireAuthorization(Permissions.Reports);

        g.MapGet("/devices.csv", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var violating = await DevicesApi.Violating(db);
            var devices = await db.Devices.Filter(user).Include(d => d.Policy).OrderBy(d => d.Name).ToListAsync();
            var csv = new CsvWriter("Name", "Group", "Manufacturer", "Model", "Serial", "IMEI", "Android", "Agent",
                "Battery %", "Storage free (GB)", "Storage total (GB)", "Network", "Online", "Compliant", "Rooted",
                "Lost mode", "Policy", "Last seen (UTC)", "Enrolled (UTC)");
            foreach (var d in devices)
                csv.Row(d.Name, d.Group, d.Manufacturer, d.Model, d.Serial, d.Imei, d.AndroidVersion, d.AgentVersion,
                    d.BatteryLevel, Gb(d.StorageFree), Gb(d.StorageTotal), d.NetworkType,
                    DevicesApi.IsOnline(d) ? "yes" : "no", DevicesApi.IsCompliant(d, violating) ? "yes" : "no",
                    d.IsRooted == true ? "yes" : "no", d.LostMode ? "yes" : "no", d.Policy?.Name,
                    Utc(d.LastSeenAt), Utc(d.EnrolledAt));
            return csv.File("devices");
        }).RequireAuthorization(Permissions.Reports);

        g.MapGet("/compliance.csv", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var names = await db.Devices.Filter(user).ToDictionaryAsync(d => d.Id, d => d.Name);
            var rules = await db.ComplianceRules.ToDictionaryAsync(r => r.Id, r => r);
            var open = await db.Violations.Where(v => v.ResolvedAt == null).OrderByDescending(v => v.DetectedAt).ToListAsync();
            var csv = new CsvWriter("Device", "Rule", "Problem", "Action", "Detected (UTC)", "Action taken (UTC)");
            foreach (var v in open.Where(v => names.ContainsKey(v.DeviceId)))
                csv.Row(names[v.DeviceId], rules.GetValueOrDefault(v.RuleId)?.Name, v.Details,
                    rules.GetValueOrDefault(v.RuleId)?.Action, Utc(v.DetectedAt), Utc(v.ActionTakenAt));
            return csv.File("compliance");
        }).RequireAuthorization(Permissions.Reports, Permissions.Compliance);

        g.MapGet("/alerts.csv", async (MdmDb db, ClaimsPrincipal user) =>
        {
            var ids = (await db.Devices.Filter(user).Select(d => d.Id).ToListAsync()).ToHashSet();
            var scoped = Scope.Groups(user) != null;
            var names = await db.Devices.Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name);
            var list = await db.Alerts.OrderByDescending(a => a.Id).Take(2000).ToListAsync();
            var csv = new CsvWriter("When (UTC)", "Severity", "Title", "Details", "Device", "Acknowledged");
            foreach (var a in list.Where(a => !scoped || (a.DeviceId != null && ids.Contains(a.DeviceId.Value))))
                csv.Row(Utc(a.At), a.Severity, a.Title, a.Details,
                    a.DeviceId != null ? names.GetValueOrDefault(a.DeviceId.Value) : null, a.Acknowledged ? "yes" : "no");
            return csv.File("alerts");
        }).RequireAuthorization(Permissions.Reports, Permissions.Alerts);

        g.MapGet("/audit.csv", async (MdmDb db, ClaimsPrincipal user, string? search) =>
        {
            // Audit log is only for users who can see all devices (same rule as /api/audit).
            if (Scope.Groups(user) != null)
                return Results.Json(new { error = "The audit log is only for users who can see all devices." }, statusCode: 403);
            var q = db.Audit.AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var t = search.Trim();
                q = q.Where(a => a.Actor.Contains(t) || a.Action.Contains(t)
                    || (a.Target != null && a.Target.Contains(t)) || (a.Details != null && a.Details.Contains(t)));
            }
            var rows = await q.OrderByDescending(a => a.Id).Take(50000).ToListAsync();
            var csv = new CsvWriter("When (UTC)", "Actor", "Action", "Target", "Details", "IP");
            foreach (var a in rows)
                csv.Row(a.At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), a.Actor, a.Action, a.Target, a.Details, a.Ip);
            return csv.File("audit-log");
        }).RequireAuthorization(Roles.Admin);

        g.MapGet("/apps.csv", async (MdmDb db, ClaimsPrincipal user) =>
        {
            // App inventory across the fleet, counted per package.
            var devices = await db.Devices.Filter(user).Where(d => d.InstalledAppsJson != null).ToListAsync();
            var counts = new Dictionary<string, (string label, int count, bool system)>();
            foreach (var d in devices)
            {
                try
                {
                    var apps = System.Text.Json.JsonSerializer.Deserialize<List<AgentApi.AppInfo>>(d.InstalledAppsJson!, PoliciesApi.Json);
                    foreach (var a in apps ?? new())
                    {
                        var cur = counts.GetValueOrDefault(a.PackageName);
                        counts[a.PackageName] = (a.Label ?? cur.label ?? a.PackageName, cur.count + 1, a.System);
                    }
                }
                catch { }
            }
            var csv = new CsvWriter("App", "Package", "Installs", "System app");
            foreach (var kv in counts.OrderByDescending(x => x.Value.count))
                csv.Row(kv.Value.label, kv.Key, kv.Value.count, kv.Value.system ? "yes" : "no");
            return csv.File("app-inventory");
        }).RequireAuthorization(Permissions.Reports, Permissions.Activity);
    }

    static string Gb(long? bytes) => bytes == null ? "" : (bytes.Value / 1024.0 / 1024 / 1024).ToString("F1", CultureInfo.InvariantCulture);
    static string Utc(DateTime? t) => t?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";

    /// <summary>Minimal RFC-4180 CSV builder.</summary>
    class CsvWriter
    {
        readonly StringBuilder _sb = new();
        public CsvWriter(params string[] headers) => Row(headers);
        public void Row(params object?[] cells) => _sb.Append(string.Join(',', cells.Select(Esc))).Append("\r\n");
        static string Esc(object? v)
        {
            var s = v?.ToString() ?? "";
            // Names typed by staff or sent by a phone must not run as a formula when the file is opened in Excel.
            // Plain numbers and phone numbers such as "+91 98..." stay as they are.
            if (v is string && s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !s.All(c => char.IsAsciiDigit(c) || c is '+' or '-' or '.' or ' '))
                s = "'" + s;
            return s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r')
                ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
        public IResult File(string name) =>
            Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(_sb.ToString())).ToArray(),
                "text/csv", $"{name}-{DateTime.UtcNow:yyyyMMdd}.csv");
    }
}
