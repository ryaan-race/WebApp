using MdmServer.Data;

namespace MdmServer.Services;

/// <summary>
/// Runs automatic disaster-recovery backups on a schedule and prunes old ones.
/// Idle until an admin turns auto-backup on (Settings on the Disaster recovery page).
/// </summary>
public class BackupScheduler(IServiceScopeFactory scopes, ILogger<BackupScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Tick(); }
            catch (Exception e) { log.LogWarning(e, "Automatic backup failed"); }
            await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken);
        }
    }

    async Task Tick()
    {
        using var scope = scopes.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        if (await settings.Get(SettingKeys.BackupEnabled) != "1") return;

        var interval = Math.Clamp(int.TryParse(await settings.Get(SettingKeys.BackupIntervalHours), out var h) ? h : 24, 1, 24 * 30);
        var last = DateTime.TryParse(await settings.Get(SettingKeys.BackupLastAt), null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var lt) ? lt : DateTime.MinValue;
        if (DateTime.UtcNow - last < TimeSpan.FromHours(interval)) return;

        var backup = scope.ServiceProvider.GetRequiredService<BackupService>();
        var info = await backup.Create();
        var retention = Math.Clamp(int.TryParse(await settings.Get(SettingKeys.BackupRetention), out var r) ? r : 7, 1, 365);
        backup.Prune(retention);

        await settings.Set(SettingKeys.BackupLastAt, DateTime.UtcNow.ToString("O"));
        var db = scope.ServiceProvider.GetRequiredService<MdmDb>();
        var audit = scope.ServiceProvider.GetRequiredService<Audit>();
        audit.Log("backup.auto", info.Name, $"{info.Bytes / 1024} KB");
        await db.SaveChangesAsync();
        log.LogInformation("Automatic backup created: {Name} ({Bytes} bytes)", info.Name, info.Bytes);
    }
}
