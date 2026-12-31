using MdmServer.Data;
using MdmServer.Services;

namespace MdmServer.Api;

/// <summary>
/// System-health monitoring: a live status snapshot and the scheduled email digest
/// (default every 6 hours). Admin-only — it reports server internals.
/// </summary>
public static class HealthApi
{
    public record HealthEmailSettings(bool Enabled, string? To, int? IntervalHours,
        string? Subject, string? Title, string? Intro, string? Footer, string? Accent, string? Style);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/health-report").RequireAuthorization(Roles.Admin);

        // Live status snapshot (for an in-console view).
        g.MapGet("/status", async (HealthMonitor monitor) =>
        {
            var s = await monitor.Collect();
            return Results.Ok(new
            {
                overall = s.Overall.ToString().ToLowerInvariant(),
                at = s.At,
                checks = s.Checks.Select(c => new { c.Label, level = c.Level.ToString().ToLowerInvariant(), c.Value, c.Note })
            });
        });

        // Current email-digest settings (with the SMTP-configured flag so the UI can warn).
        g.MapGet("/settings", async (SettingsStore st, HealthEmailSender sender) =>
        {
            var org = await st.Get(SettingKeys.OrganizationName) ?? "Prime Shield";
            var d = HealthEmail.Defaults(org);
            var tpl = await sender.LoadTemplate(org);
            return Results.Ok(new
            {
                enabled = await st.Get(SettingKeys.HealthEmailEnabled) == "1",
                to = await st.Get(SettingKeys.HealthEmailTo) ?? await st.Get(SettingKeys.SmtpTo),
                intervalHours = int.TryParse(await st.Get(SettingKeys.HealthEmailIntervalHours), out var h) ? h : 6,
                lastSentAt = await st.Get(SettingKeys.HealthEmailLastAt),
                smtpConfigured = !string.IsNullOrWhiteSpace(await st.Get(SettingKeys.SmtpHost))
                                 && !string.IsNullOrWhiteSpace(await st.Get(SettingKeys.SmtpFrom)),
                subject = tpl.Subject, title = tpl.Title, intro = tpl.Intro, footer = tpl.Footer, accent = tpl.Accent, style = tpl.Style,
                styles = HealthEmail.Styles,
                defaults = new { d.Subject, d.Title, d.Intro, d.Footer, d.Accent, d.Style }
            });
        });

        g.MapPut("/settings", async (HealthEmailSettings req, SettingsStore st, MdmDb db, Audit audit) =>
        {
            if (req.Accent != null && !System.Text.RegularExpressions.Regex.IsMatch(req.Accent, "^#[0-9a-fA-F]{6}$"))
                return Results.BadRequest(new { error = "Accent must be a hex colour like #2563eb." });
            var interval = Math.Clamp(req.IntervalHours ?? 6, 1, 24 * 7);

            if (Emails.Error(req.To, many: true) is { } mailError) return Results.BadRequest(new { error = mailError });
            await st.Set(SettingKeys.HealthEmailEnabled, req.Enabled ? "1" : "0");
            await st.Set(SettingKeys.HealthEmailTo, Clean(req.To));
            await st.Set(SettingKeys.HealthEmailIntervalHours, interval.ToString());
            await st.Set(SettingKeys.HealthEmailSubject, Clean(req.Subject));
            await st.Set(SettingKeys.HealthEmailTitle, Clean(req.Title));
            await st.Set(SettingKeys.HealthEmailIntro, Clean(req.Intro));
            await st.Set(SettingKeys.HealthEmailFooter, Clean(req.Footer));
            await st.Set(SettingKeys.HealthEmailAccent, Clean(req.Accent));
            await st.Set(SettingKeys.HealthEmailStyle, HealthEmail.NormalizeStyle(req.Style));
            audit.Log("health_email.settings", null, req.Enabled ? $"on, every {interval}h" : "off");
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        // Send the digest right now (the "Send test" button). Returns the real SMTP error if it fails.
        g.MapPost("/test", async (HealthEmailSender sender, Audit audit, MdmDb db) =>
        {
            var (ok, error) = await sender.SendNow("test");
            audit.Log("health_email.test", null, ok ? "sent" : error);
            await db.SaveChangesAsync();
            return ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error });
        });

        // Rendered HTML of the current snapshot + stored template, for a live preview iframe.
        g.MapGet("/preview", async (HealthMonitor monitor, HealthEmailSender sender, SettingsStore st) =>
        {
            var org = await st.Get(SettingKeys.OrganizationName) ?? "Prime Shield";
            var snap = await monitor.Collect();
            var (logoUrl, company) = await sender.Branding(snap);
            var html = HealthEmail.Html(await sender.LoadTemplate(org), snap, logoUrl, company);
            return Results.Content(html, "text/html");
        });
    }

    static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
