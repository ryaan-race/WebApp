using System.Text;
using MdmServer.Api;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>Emails the fleet-summary report on a schedule (daily or weekly, at a chosen UTC hour).
/// Idle until an admin turns it on in Reports → Scheduled email. Uses the SMTP settings to send.</summary>
public class ReportEmailScheduler(IServiceScopeFactory scopes, ILogger<ReportEmailScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Tick(); }
            catch (Exception e) { log.LogWarning(e, "Scheduled report failed"); }
            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }

    async Task Tick()
    {
        using var scope = scopes.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        if (await settings.Get(SettingKeys.ReportEmailEnabled) != "1") return;

        var now = DateTime.UtcNow;
        var freq = (await settings.Get(SettingKeys.ReportEmailFrequency) ?? "weekly").ToLowerInvariant();
        var hour = Math.Clamp(int.TryParse(await settings.Get(SettingKeys.ReportEmailHour), out var h) ? h : 8, 0, 23);
        var dow = Math.Clamp(int.TryParse(await settings.Get(SettingKeys.ReportEmailDow), out var d) ? d : 1, 0, 6);
        var last = DateTime.TryParse(await settings.Get(SettingKeys.ReportEmailLastAt), null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var lt) ? lt : DateTime.MinValue;

        bool due;
        if (freq == "daily") due = now.Hour >= hour && last.Date < now.Date;
        else due = (int)now.DayOfWeek == dow && now.Hour >= hour && (now - last) > TimeSpan.FromDays(6);
        if (!due) return;

        var sender = scope.ServiceProvider.GetRequiredService<ReportEmailSender>();
        var (ok, error) = await sender.SendNow();
        await settings.Set(SettingKeys.ReportEmailLastAt, now.ToString("O"));
        await scope.ServiceProvider.GetRequiredService<MdmDb>().SaveChangesAsync();
        if (ok) log.LogInformation("Scheduled fleet report sent");
        else log.LogWarning("Scheduled report not sent: {Error}", error);
    }
}

/// <summary>Builds the fleet snapshot + devices CSV and emails it. Shared by the scheduler and the
/// "Send now" button.</summary>
public class ReportEmailSender(MdmDb db, SettingsStore settings, StoragePaths paths)
{
    public async Task<(bool ok, string? error)> SendNow()
    {
        var host = await settings.Get(SettingKeys.SmtpHost);
        var from = await settings.Get(SettingKeys.SmtpFrom);
        var to = await settings.Get(SettingKeys.ReportEmailTo);
        if (string.IsNullOrWhiteSpace(to)) to = await settings.Get(SettingKeys.SmtpTo);
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
            return (false, "Email isn't configured. Set the SMTP server, From and a recipient first.");

        var port = int.TryParse(await settings.Get(SettingKeys.SmtpPort), out var pp) ? pp : 587;
        var user = await settings.Get(SettingKeys.SmtpUser);
        var pass = await settings.Get(SettingKeys.SmtpPassword);
        var ssl = Alerts.WantSsl(port, await settings.Get(SettingKeys.SmtpUseSsl) == "1");

        var snap = await Collect();
        var (logoUrl, company) = await Branding(snap.BaseUrl);
        var accent = await settings.Get(SettingKeys.BrandAccent) ?? "#2563eb";
        var theme = HealthEmail.ThemeOf(await settings.Get(SettingKeys.HealthEmailStyle));
        var html = ReportEmail.Html(snap, accent, logoUrl, company, theme);
        var text = ReportEmail.Text(snap);
        var csv = await DevicesCsv();
        var subject = $"{snap.Org} fleet report — {snap.At:yyyy-MM-dd}";
        var attach = new[] { ($"devices-{snap.At:yyyyMMdd}.csv", csv, "text/csv") };

        try
        {
            await Alerts.SendHtmlEmail(host!, port, ssl, user, pass, from!, to!, subject, html, text, attach);
            return (true, null);
        }
        catch (Exception e) { return (false, e.Message); }
    }

    /// <summary>Renders the report HTML for the current fleet, for a live preview (no send).</summary>
    public async Task<string> PreviewHtml()
    {
        var snap = await Collect();
        var (logoUrl, company) = await Branding(snap.BaseUrl);
        var accent = await settings.Get(SettingKeys.BrandAccent) ?? "#2563eb";
        var theme = HealthEmail.ThemeOf(await settings.Get(SettingKeys.HealthEmailStyle));
        return ReportEmail.Html(snap, accent, logoUrl, company, theme);
    }

    public async Task<ReportEmail.Snapshot> Collect()
    {
        var violating = await DevicesApi.Violating(db);
        var devices = await db.Devices.Where(d => d.Status == DeviceStatus.Active).Include(d => d.Policy).ToListAsync();
        var total = devices.Count;
        var online = devices.Count(DevicesApi.IsOnline);
        var compliant = devices.Count(d => DevicesApi.IsCompliant(d, violating));
        var groups = devices.Where(d => d.Group != null).GroupBy(d => d.Group!)
            .Select(x => (x.Key, x.Count())).OrderByDescending(x => x.Item2).ToList();
        var android = devices.Where(d => d.AndroidVersion != null).GroupBy(d => d.AndroidVersion!)
            .Select(x => ($"Android {x.Key}", x.Count())).OrderByDescending(x => x.Item2).ToList();
        var openAlerts = await db.Alerts.CountAsync(a => !a.Acknowledged);
        var org = await settings.Get(SettingKeys.OrganizationName) ?? "Prime Shield";
        var baseUrl = await settings.Get(SettingKeys.PublicBaseUrl);
        return new ReportEmail.Snapshot(total, online, total - online, compliant, total - compliant,
            devices.Count(d => d.IsRooted == true), devices.Count(d => d.LostMode), openAlerts,
            groups, android, DateTime.UtcNow, org, baseUrl?.TrimEnd('/'));
    }

    async Task<byte[]> DevicesCsv()
    {
        var violating = await DevicesApi.Violating(db);
        var devices = await db.Devices.Include(d => d.Policy).OrderBy(d => d.Name).ToListAsync();
        var sb = new StringBuilder();
        void Row(params object?[] cells) => sb.Append(string.Join(',', cells.Select(c =>
        {
            var s = c?.ToString() ?? "";
            return s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }))).Append("\r\n");
        Row("Name", "Group", "Manufacturer", "Model", "Serial", "Android", "Agent", "Battery %", "Online", "Compliant", "Rooted", "Lost mode", "Policy", "Last seen (UTC)");
        foreach (var d in devices)
            Row(d.Name, d.Group, d.Manufacturer, d.Model, d.Serial, d.AndroidVersion, d.AgentVersion, d.BatteryLevel,
                DevicesApi.IsOnline(d) ? "yes" : "no", DevicesApi.IsCompliant(d, violating) ? "yes" : "no",
                d.IsRooted == true ? "yes" : "no", d.LostMode ? "yes" : "no", d.Policy?.Name,
                d.LastSeenAt?.ToString("yyyy-MM-dd HH:mm") ?? "");
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    async Task<(string? logoUrl, string? company)> Branding(string? baseUrl)
    {
        var company = await settings.Get(SettingKeys.CompanyName);
        string? logoUrl = null;
        if (File.Exists(paths.BrandLogo) && !string.IsNullOrWhiteSpace(baseUrl))
        {
            var ver = Uri.EscapeDataString(await settings.Get(SettingKeys.BrandLogoAt) ?? "1");
            logoUrl = $"{baseUrl!.TrimEnd('/')}/brand/logo?v={ver}";
        }
        return (logoUrl, string.IsNullOrWhiteSpace(company) ? null : company);
    }
}
