using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>Prunes old history rows so the database does not grow without bound.
/// Only trims TELEMETRY HISTORY (locations, battery samples, app-install events, app-usage days,
/// geofence events) and completed command records older than the retention window. It never touches
/// devices, policies, users, alerts, compliance violations or the audit log.</summary>
public class RetentionService(IServiceScopeFactory scopes, ILogger<RetentionService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Tick(); }
            catch (Exception e) { log.LogWarning(e, "Retention pruning failed"); }
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }

    async Task Tick()
    {
        using var scope = scopes.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        if (await settings.Get(SettingKeys.RetentionEnabled) != "1") return;

        var last = DateTime.TryParse(await settings.Get(SettingKeys.RetentionLastAt), null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var lt) ? lt : DateTime.MinValue;
        if (DateTime.UtcNow - last < TimeSpan.FromHours(20)) return; // once a day is plenty

        var pruner = scope.ServiceProvider.GetRequiredService<RetentionPruner>();
        var (total, _) = await pruner.Prune();
        await settings.Set(SettingKeys.RetentionLastAt, DateTime.UtcNow.ToString("O"));
        await scope.ServiceProvider.GetRequiredService<MdmDb>().SaveChangesAsync();
        if (total > 0) log.LogInformation("Retention pruned {Count} old history rows", total);
    }
}

/// <summary>Does the actual pruning. Shared by the scheduler and the "Prune now" button.</summary>
public class RetentionPruner(MdmDb db, SettingsStore settings)
{
    public const int DefaultDays = 90;

    public async Task<int> Days() =>
        Math.Clamp(int.TryParse(await settings.Get(SettingKeys.RetentionDays), out var d) ? d : DefaultDays, 7, 3650);

    /// <returns>(total rows removed, per-table breakdown).</returns>
    public async Task<(int total, Dictionary<string, int> byTable)> Prune()
    {
        var days = await Days();
        var cutoff = DateTime.UtcNow.AddDays(-days);
        var cutoffDay = cutoff.ToString("yyyy-MM-dd");
        var by = new Dictionary<string, int>();

        by["Locations"] = await db.Locations.Where(x => x.At < cutoff).ExecuteDeleteAsync();
        by["Battery samples"] = await db.BatterySamples.Where(x => x.At < cutoff).ExecuteDeleteAsync();
        by["App events"] = await db.AppEvents.Where(x => x.At < cutoff).ExecuteDeleteAsync();
        by["Geofence events"] = await db.GeofenceEvents.Where(x => x.At < cutoff).ExecuteDeleteAsync();
        by["App usage days"] = await db.AppUsage.Where(x => string.Compare(x.Day, cutoffDay) < 0).ExecuteDeleteAsync();
        by["Data usage days"] = await db.DataUsage.Where(x => string.Compare(x.Day, cutoffDay) < 0).ExecuteDeleteAsync();
        // Resolved help requests only; an open one stays until someone handles it.
        by["Resolved help requests"] = await db.HelpRequests.Where(x => x.ResolvedAt != null && x.ResolvedAt < cutoff).ExecuteDeleteAsync();
        // Finished commands only. A pending or sent one must stay until the phone reports back: it may be
        // the erase or lock waiting for a lost phone to come online.
        by["Old commands"] = await db.Commands.Where(x => x.CreatedAt < cutoff
                && x.Status != CommandStatus.Pending && x.Status != CommandStatus.Sent).ExecuteDeleteAsync();

        return (by.Values.Sum(), by);
    }
}
