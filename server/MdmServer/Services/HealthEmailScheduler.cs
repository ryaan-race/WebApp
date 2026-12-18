using MdmServer.Data;

namespace MdmServer.Services;

/// <summary>Sends the system-health email digest on a schedule (default every 6 hours = 4/day).
/// Idle until an admin turns it on (Settings → Health email). Needs SMTP configured to deliver.</summary>
public class HealthEmailScheduler(IServiceScopeFactory scopes, ILogger<HealthEmailScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Tick(); }
            catch (Exception e) { log.LogWarning(e, "Health email digest failed"); }
            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }

    async Task Tick()
    {
        using var scope = scopes.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        if (await settings.Get(SettingKeys.HealthEmailEnabled) != "1") return;

        var interval = Math.Clamp(int.TryParse(await settings.Get(SettingKeys.HealthEmailIntervalHours), out var h) ? h : 6, 1, 24 * 7);
        var last = DateTime.TryParse(await settings.Get(SettingKeys.HealthEmailLastAt), null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var lt) ? lt : DateTime.MinValue;
        if (DateTime.UtcNow - last < TimeSpan.FromHours(interval)) return;

        var sender = scope.ServiceProvider.GetRequiredService<HealthEmailSender>();
        var (ok, error) = await sender.SendNow("digest");
        // Record the attempt either way, so a mis-configured SMTP does not retry every 15 minutes.
        await settings.Set(SettingKeys.HealthEmailLastAt, DateTime.UtcNow.ToString("O"));
        var db = scope.ServiceProvider.GetRequiredService<MdmDb>();
        await db.SaveChangesAsync();
        if (ok) log.LogInformation("Health digest sent");
        else log.LogWarning("Health digest not sent: {Error}", error);
    }
}

/// <summary>Builds the current health snapshot and emails it. Shared by the scheduler and the
/// "send test" button so both go through the exact same path.</summary>
public class HealthEmailSender(HealthMonitor monitor, SettingsStore settings, StoragePaths paths)
{
    /// <returns>(ok, error). error is null on success, or a human-readable reason.</returns>
    public async Task<(bool ok, string? error)> SendNow(string reason)
    {
        var host = await settings.Get(SettingKeys.SmtpHost);
        var from = await settings.Get(SettingKeys.SmtpFrom);
        var to = await settings.Get(SettingKeys.HealthEmailTo);
        if (string.IsNullOrWhiteSpace(to)) to = await settings.Get(SettingKeys.SmtpTo);
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
            return (false, "Email isn't configured. Set the SMTP server, From and a recipient first.");

        var port = int.TryParse(await settings.Get(SettingKeys.SmtpPort), out var pp) ? pp : 587;
        var user = await settings.Get(SettingKeys.SmtpUser);
        var pass = await settings.Get(SettingKeys.SmtpPassword);
        var ssl = Alerts.WantSsl(port, await settings.Get(SettingKeys.SmtpUseSsl) == "1");

        var snap = await monitor.Collect();
        var tpl = await LoadTemplate(snap.Org);
        var (logoUrl, company) = await Branding(snap);
        var html = HealthEmail.Html(tpl, snap, logoUrl, company);
        var text = HealthEmail.Text(snap);
        var subject = HealthEmail.Subject(tpl, snap);

        try
        {
            await Alerts.SendHtmlEmail(host!, port, ssl, user, pass, from!, to!, subject, html, text);
            return (true, null);
        }
        catch (Exception e) { return (false, e.Message); }
    }

    public async Task<HealthEmail.Template> LoadTemplate(string org)
    {
        var d = HealthEmail.Defaults(org);
        return new HealthEmail.Template(
            Subject: await settings.Get(SettingKeys.HealthEmailSubject) ?? d.Subject,
            Title: await settings.Get(SettingKeys.HealthEmailTitle) ?? d.Title,
            Intro: await settings.Get(SettingKeys.HealthEmailIntro) ?? d.Intro,
            Footer: await settings.Get(SettingKeys.HealthEmailFooter) ?? d.Footer,
            Accent: await settings.Get(SettingKeys.HealthEmailAccent) ?? d.Accent,
            Style: HealthEmail.NormalizeStyle(await settings.Get(SettingKeys.HealthEmailStyle)));
    }

    /// <summary>The company name + an absolute logo URL for the email header (null when there is no
    /// uploaded logo or no public base URL for an email client to fetch it from).</summary>
    public async Task<(string? logoUrl, string? company)> Branding(HealthMonitor.Snapshot snap)
    {
        var company = await settings.Get(SettingKeys.CompanyName);
        string? logoUrl = null;
        if (File.Exists(paths.BrandLogo) && !string.IsNullOrWhiteSpace(snap.BaseUrl))
        {
            var ver = Uri.EscapeDataString(await settings.Get(SettingKeys.BrandLogoAt) ?? "1");
            logoUrl = $"{snap.BaseUrl!.TrimEnd('/')}/brand/logo?v={ver}";
        }
        return (logoUrl, string.IsNullOrWhiteSpace(company) ? null : company);
    }
}
