using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>Creates dashboard alerts and forwards them to the configured channels (webhook: Slack/Teams/generic, and email).</summary>
public class Alerts(MdmDb db, LiveHub live, IHttpClientFactory http, SettingsStore store, ILogger<Alerts> log)
{
    static readonly Dictionary<string, int> Rank = new() { ["info"] = 0, ["warning"] = 1, ["critical"] = 2 };

    /// <summary>Raises a low-battery alert when enabled and the device is below the set level and not charging,
    /// at most once per device per day. Called on check-in.</summary>
    public async Task LowBatteryCheck(Device device)
    {
        if (await store.Get(SettingKeys.LowBatteryEnabled) != "1") return;
        if (device.Charging == true || device.BatteryLevel is not int level) return;
        var threshold = int.TryParse(await store.Get(SettingKeys.LowBatteryThreshold), out var t) ? Math.Clamp(t, 1, 100) : 15;
        if (level > threshold) return;
        var since = DateTime.UtcNow.AddHours(-20);
        var alreadyWarned = await db.Alerts.AnyAsync(a => a.DeviceId == device.Id && a.Title == "Low battery" && a.At > since);
        if (alreadyWarned) return;
        await Raise("warning", "Low battery", $"Battery is at {level}% and not charging.", device);
    }

    public async Task Raise(string severity, string title, string? details, Device? device)
    {
        var alert = new Alert
        {
            Severity = severity, Title = title, Details = details, DeviceId = device?.Id, DeviceGroup = device?.Group
        };
        db.Alerts.Add(alert);
        live.Publish("alert", new { title, severity, deviceId = device?.Id }, device?.Group);
        await NotifyExternal(severity, title, details, device);
    }

    /// <summary>Sends the alert to the configured outbound channels, respecting the minimum-severity filter.</summary>
    public async Task NotifyExternal(string severity, string title, string? details, Device? device)
    {
        var settings = await db.Settings.ToDictionaryAsync(s => s.Key, s => s.Value);
        string? Get(string k) => settings.GetValueOrDefault(k);

        var min = Get(SettingKeys.AlertMinSeverity) ?? "info";
        if (Rank.GetValueOrDefault(severity, 0) < Rank.GetValueOrDefault(min, 0)) return;

        var line = $"[{severity.ToUpperInvariant()}] {title}" + (device != null ? $" — {device.Name}" : "") + (details != null ? $"\n{details}" : "");

        // --- Webhook (Slack / Teams / generic) ---
        var url = Get(SettingKeys.WebhookUrl);
        if (!string.IsNullOrWhiteSpace(url))
        {
            var type = (Get(SettingKeys.WebhookType) ?? "generic").ToLowerInvariant();
            var payload = type switch
            {
                "slack" => JsonSerializer.Serialize(new { text = line }),
                "teams" => JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["@type"] = "MessageCard", ["@context"] = "https://schema.org/extensions",
                    ["themeColor"] = severity == "critical" ? "D13438" : severity == "warning" ? "B7791F" : "2563EB",
                    ["summary"] = title, ["title"] = title,
                    ["text"] = (device != null ? $"**{device.Name}** — " : "") + (details ?? title)
                }),
                _ => JsonSerializer.Serialize(new
                {
                    text = line, title, severity, details,
                    device = device == null ? null : new { device.Id, device.Name, device.Group, device.Serial }
                })
            };
            _ = Task.Run(async () =>
            {
                try
                {
                    using var res = await http.CreateClient().PostAsync(url, new StringContent(payload, Encoding.UTF8, "application/json"));
                    if (!res.IsSuccessStatusCode) log.LogWarning("Webhook returned {Status}", res.StatusCode);
                }
                catch (Exception e) { log.LogWarning(e, "Webhook failed"); }
            });
        }

        // --- Email (SMTP) ---
        var host = Get(SettingKeys.SmtpHost);
        var from = Get(SettingKeys.SmtpFrom);
        var to = Get(SettingKeys.SmtpTo);
        if (!string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to))
        {
            var port = int.TryParse(Get(SettingKeys.SmtpPort), out var pp) ? pp : 587;
            var user = Get(SettingKeys.SmtpUser);
            var pass = await store.Get(SettingKeys.SmtpPassword); // encrypted at rest, so not from the raw dictionary
            var ssl = WantSsl(port, Get(SettingKeys.SmtpUseSsl) == "1");
            var body = line + (device != null ? $"\n\nDevice: {device.Name} ({device.Serial})\nGroup: {device.Group ?? "—"}" : "") + $"\n\nSent by Prime Shield at {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC.";
            _ = Task.Run(async () =>
            {
                try { await SendEmail(host, port, ssl, user, pass, from, to, $"[MDM {severity}] {title}", body); }
                catch (Exception e) { log.LogWarning(e, "Email alert failed"); }
            });
        }
    }

    /// <summary>Whether to enable TLS. Submission ports 587 (STARTTLS) and 465 (implicit) always use it;
    /// Gmail and the common relays reject plain-text on 587, so include it even without the explicit flag.</summary>
    public static bool WantSsl(int port, bool explicitFlag) => explicitFlag || port == 465 || port == 587;

    /// <summary>Sends one email. Throws on failure (used by the test button to report the reason).</summary>
    public static async Task SendEmail(string host, int port, bool ssl, string? user, string? pass, string from, string to, string subject, string body)
    {
        using var msg = new MailMessage { From = new MailAddress(from), Subject = subject, Body = body };
        foreach (var addr in to.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            msg.To.Add(addr);
        using var client = new SmtpClient(host, port) { EnableSsl = ssl, DeliveryMethod = SmtpDeliveryMethod.Network };
        if (!string.IsNullOrWhiteSpace(user)) client.Credentials = new NetworkCredential(user, pass);
        await client.SendMailAsync(msg);
    }

    /// <summary>Sends one HTML email (with a plain-text fallback), optionally with file attachments. Throws on failure.</summary>
    public static async Task SendHtmlEmail(string host, int port, bool ssl, string? user, string? pass, string from, string to, string subject, string html, string? textFallback = null, IEnumerable<(string name, byte[] bytes, string contentType)>? attachments = null)
    {
        using var msg = new MailMessage { From = new MailAddress(from), Subject = subject, Body = textFallback ?? "Open this message in an HTML-capable mail client.", IsBodyHtml = false };
        foreach (var addr in to.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            msg.To.Add(addr);
        var htmlView = AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, "text/html");
        msg.AlternateViews.Add(htmlView);
        var streams = new List<Stream>();
        if (attachments != null)
            foreach (var (name, bytes, contentType) in attachments)
            {
                var ms = new MemoryStream(bytes);
                streams.Add(ms);
                msg.Attachments.Add(new Attachment(ms, name, contentType));
            }
        try
        {
            using var client = new SmtpClient(host, port) { EnableSsl = ssl, DeliveryMethod = SmtpDeliveryMethod.Network };
            if (!string.IsNullOrWhiteSpace(user)) client.Credentials = new NetworkCredential(user, pass);
            await client.SendMailAsync(msg);
        }
        finally { foreach (var s in streams) s.Dispose(); }
    }
}
