using MdmServer.Api;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>Emails a daily summary of open alerts at a chosen UTC hour. Idle until an admin turns it
/// on in Alerts → Daily digest. Uses the SMTP settings to send.</summary>
public class AlertDigestScheduler(IServiceScopeFactory scopes, ILogger<AlertDigestScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Tick(); }
            catch (Exception e) { log.LogWarning(e, "Alert digest failed"); }
            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }

    async Task Tick()
    {
        using var scope = scopes.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        if (await settings.Get(SettingKeys.AlertDigestEnabled) != "1") return;

        var now = DateTime.UtcNow;
        var hour = Math.Clamp(int.TryParse(await settings.Get(SettingKeys.AlertDigestHour), out var h) ? h : 8, 0, 23);
        var last = DateTime.TryParse(await settings.Get(SettingKeys.AlertDigestLastAt), null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var lt) ? lt : DateTime.MinValue;
        if (!(now.Hour >= hour && last.Date < now.Date)) return;

        var sender = scope.ServiceProvider.GetRequiredService<AlertDigestSender>();
        var (ok, error, skipped) = await sender.SendNow();
        // Record the run whether we sent or deliberately skipped an empty digest, so we don't retry all day.
        if (ok || skipped)
            await settings.Set(SettingKeys.AlertDigestLastAt, now.ToString("O"));
        await scope.ServiceProvider.GetRequiredService<MdmDb>().SaveChangesAsync();
        if (ok) log.LogInformation("Alert digest sent");
        else if (skipped) log.LogInformation("Alert digest skipped (no open alerts)");
        else log.LogWarning("Alert digest not sent: {Error}", error);
    }
}

/// <summary>Builds the alert-digest snapshot and emails it. Shared by the scheduler and "Send now".</summary>
public class AlertDigestSender(MdmDb db, SettingsStore settings, StoragePaths paths)
{
    static readonly string[] SevRank = { "info", "warning", "critical" };
    static int Rank(string s) => Math.Max(0, Array.IndexOf(SevRank, (s ?? "warning").ToLowerInvariant()));

    /// <summary>Returns (ok, error, skippedEmpty). skippedEmpty is true when configured to skip and there
    /// were no qualifying open alerts — a success state that still advances the schedule.</summary>
    /// <summary>Renders the digest HTML for the current open alerts, for a live preview (no send).</summary>
    public async Task<string> PreviewHtml()
    {
        var minRank = Rank(await settings.Get(SettingKeys.AlertDigestMinSeverity) ?? "info");
        var open = await db.Alerts.Where(a => !a.Acknowledged).OrderByDescending(a => a.Id).Take(500).ToListAsync();
        open = open.Where(a => Rank(a.Severity) >= minRank).ToList();
        var names = await db.Devices.ToDictionaryAsync(d => d.Id, d => d.Name);
        var rows = open.Take(40).Select(a => new AlertDigest.Row(a.Severity, a.Title, a.Details,
            a.DeviceId != null ? names.GetValueOrDefault(a.DeviceId.Value) : null, a.At)).ToList();
        var org = await settings.Get(SettingKeys.OrganizationName) ?? "Prime Shield";
        var baseUrl = (await settings.Get(SettingKeys.PublicBaseUrl))?.TrimEnd('/');
        var snap = new AlertDigest.Snapshot(
            open.Count(a => a.Severity.Equals("critical", StringComparison.OrdinalIgnoreCase)),
            open.Count(a => a.Severity.Equals("warning", StringComparison.OrdinalIgnoreCase)),
            open.Count(a => a.Severity.Equals("info", StringComparison.OrdinalIgnoreCase)),
            open.Count, open.Count, rows, DateTime.UtcNow, null, org, baseUrl);
        var (logoUrl, company) = await Branding(baseUrl);
        var accent = await settings.Get(SettingKeys.BrandAccent) ?? "#2563eb";
        var theme = HealthEmail.ThemeOf(await settings.Get(SettingKeys.HealthEmailStyle));
        return AlertDigest.Html(snap, accent, logoUrl, company, theme);
    }

    public async Task<(bool ok, string? error, bool skipped)> SendNow(bool manual = false)
    {
        var host = await settings.Get(SettingKeys.SmtpHost);
        var from = await settings.Get(SettingKeys.SmtpFrom);
        var to = await settings.Get(SettingKeys.AlertDigestTo);
        if (string.IsNullOrWhiteSpace(to)) to = await settings.Get(SettingKeys.SmtpTo);
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
            return (false, "Email isn't configured. Set the SMTP server, From and a recipient first.", false);

        var minRank = Rank(await settings.Get(SettingKeys.AlertDigestMinSeverity) ?? "info");
        var skipEmpty = await settings.Get(SettingKeys.AlertDigestSkipEmpty) == "1";

        var last = DateTime.TryParse(await settings.Get(SettingKeys.AlertDigestLastAt), null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var lt) ? lt : (DateTime?)null;

        var open = await db.Alerts.Where(a => !a.Acknowledged).OrderByDescending(a => a.Id).Take(500).ToListAsync();
        open = open.Where(a => Rank(a.Severity) >= minRank).ToList();

        if (open.Count == 0 && skipEmpty && !manual)
            return (true, null, true);

        var names = await db.Devices.ToDictionaryAsync(d => d.Id, d => d.Name);
        var rows = open.Take(40).Select(a => new AlertDigest.Row(a.Severity, a.Title, a.Details,
            a.DeviceId != null ? names.GetValueOrDefault(a.DeviceId.Value) : null, a.At)).ToList();
        var newCount = last.HasValue ? open.Count(a => a.At > last.Value) : open.Count;
        var org = await settings.Get(SettingKeys.OrganizationName) ?? "Prime Shield";
        var baseUrl = (await settings.Get(SettingKeys.PublicBaseUrl))?.TrimEnd('/');

        var snap = new AlertDigest.Snapshot(
            open.Count(a => a.Severity.Equals("critical", StringComparison.OrdinalIgnoreCase)),
            open.Count(a => a.Severity.Equals("warning", StringComparison.OrdinalIgnoreCase)),
            open.Count(a => a.Severity.Equals("info", StringComparison.OrdinalIgnoreCase)),
            newCount, open.Count, rows, DateTime.UtcNow, last, org, baseUrl);

        var (logoUrl, company) = await Branding(baseUrl);
        var accent = await settings.Get(SettingKeys.BrandAccent) ?? "#2563eb";
        var theme = HealthEmail.ThemeOf(await settings.Get(SettingKeys.HealthEmailStyle));
        var html = AlertDigest.Html(snap, accent, logoUrl, company, theme);
        var text = AlertDigest.Text(snap);
        var subject = open.Count == 0
            ? $"{org} alert digest — all clear"
            : $"{org} alert digest — {open.Count} open ({snap.Critical} critical)";

        var port = int.TryParse(await settings.Get(SettingKeys.SmtpPort), out var pp) ? pp : 587;
        var user = await settings.Get(SettingKeys.SmtpUser);
        var pass = await settings.Get(SettingKeys.SmtpPassword);
        var ssl = Alerts.WantSsl(port, await settings.Get(SettingKeys.SmtpUseSsl) == "1");

        try
        {
            await Alerts.SendHtmlEmail(host!, port, ssl, user, pass, from!, to!, subject, html, text);
            return (true, null, false);
        }
        catch (Exception e) { return (false, e.Message, false); }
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
