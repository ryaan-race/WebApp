using System.Text;
using System.Text.Json;
using MdmServer.Data;

namespace MdmServer.Services;

/// <summary>Creates dashboard alerts and forwards them to the configured webhook (Teams, Slack, etc.).</summary>
public class Alerts(MdmDb db, LiveHub live, IHttpClientFactory http, ILogger<Alerts> log)
{
    public async Task Raise(string severity, string title, string? details, Device? device)
    {
        var alert = new Alert
        {
            Severity = severity, Title = title, Details = details, DeviceId = device?.Id, DeviceGroup = device?.Group
        };
        db.Alerts.Add(alert);
        live.Publish("alert", new { title, severity, deviceId = device?.Id }, device?.Group);

        var url = (await db.Settings.FindAsync(SettingKeys.WebhookUrl))?.Value;
        if (string.IsNullOrWhiteSpace(url)) return;
        var text = $"[{severity.ToUpperInvariant()}] {title}" + (device != null ? $" — {device.Name}" : "") + (details != null ? $"\n{details}" : "");
        var payload = JsonSerializer.Serialize(new
        {
            text, title, severity, details,
            device = device == null ? null : new { device.Id, device.Name, device.Group, device.Serial }
        });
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
}
