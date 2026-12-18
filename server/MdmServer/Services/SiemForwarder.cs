using System.Text;
using System.Text.Json;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>
/// Forwards audit-log entries to an external SIEM/HTTP collector as newline-delimited JSON.
/// Idle until an admin sets a SIEM webhook URL in Settings. Tracks a cursor so each event is sent once.
/// </summary>
public class SiemForwarder(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<SiemForwarder> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Flush(stoppingToken); }
            catch (Exception e) { log.LogWarning(e, "SIEM forward failed"); }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    async Task Flush(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MdmDb>();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();

        var url = (await settings.Get(SettingKeys.SiemWebhookUrl))?.Trim();
        if (string.IsNullOrEmpty(url)) return;

        long cursor = long.TryParse(await settings.Get(SettingKeys.SiemCursor), out var c) ? c : 0;
        // On first ever run with a freshly-set URL, start from the current tail instead of replaying all history.
        if (cursor == 0)
        {
            cursor = await db.Audit.Select(a => (long?)a.Id).MaxAsync(ct) ?? 0;
            await settings.Set(SettingKeys.SiemCursor, cursor.ToString());
            await db.SaveChangesAsync(ct);
            return;
        }

        var batch = await db.Audit.Where(a => a.Id > cursor).OrderBy(a => a.Id).Take(200).ToListAsync(ct);
        if (batch.Count == 0) return;

        var payload = BuildNdjson(batch, await settings.Get(SettingKeys.OrganizationName));
        var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        var resp = await client.PostAsync(url, new StringContent(payload, Encoding.UTF8, "application/x-ndjson"), ct);
        if (!resp.IsSuccessStatusCode)
        {
            log.LogWarning("SIEM endpoint returned {Status}", (int)resp.StatusCode);
            return; // keep cursor; retry next cycle
        }
        await settings.Set(SettingKeys.SiemCursor, batch[^1].Id.ToString());
        await db.SaveChangesAsync(ct);
    }

    public static string BuildNdjson(IEnumerable<AuditEntry> entries, string? org)
    {
        var sb = new StringBuilder();
        foreach (var e in entries)
            sb.Append(JsonSerializer.Serialize(new
            {
                source = "mdm", organization = org,
                id = e.Id, time = e.At, actor = e.Actor, action = e.Action,
                target = e.Target, details = e.Details, ip = e.Ip
            })).Append('\n');
        return sb.ToString();
    }
}
