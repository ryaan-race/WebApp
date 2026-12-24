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

    static DateTime ParseUtc(string? s) => DateTime.TryParse(s, null,
        System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : DateTime.MinValue;

    async Task Tick()
    {
        using var scope = scopes.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        var backup = scope.ServiceProvider.GetRequiredService<BackupService>();
        var db = scope.ServiceProvider.GetRequiredService<MdmDb>();
        var audit = scope.ServiceProvider.GetRequiredService<Audit>();
        var now = DateTime.UtcNow;
        var changed = false;

        // Regular automatic backup (hourly cadence).
        if (await settings.Get(SettingKeys.BackupEnabled) == "1")
        {
            var interval = Math.Clamp(int.TryParse(await settings.Get(SettingKeys.BackupIntervalHours), out var h) ? h : 24, 1, 24 * 30);
            if (now - ParseUtc(await settings.Get(SettingKeys.BackupLastAt)) >= TimeSpan.FromHours(interval))
            {
                var info = await backup.Create();
                backup.Prune(Math.Clamp(int.TryParse(await settings.Get(SettingKeys.BackupRetention), out var r) ? r : 7, 1, 365), full: false);
                await settings.Set(SettingKeys.BackupLastAt, now.ToString("O"));
                audit.Log("backup.auto", info.Name, $"{info.Bytes / 1024} KB");
                log.LogInformation("Automatic backup created: {Name} ({Bytes} bytes)", info.Name, info.Bytes);
                changed = true;
            }
        }

        // Scheduled FULL deployable package (daily cadence, in days).
        if (await settings.Get(SettingKeys.FullBackupEnabled) == "1")
        {
            var days = Math.Clamp(int.TryParse(await settings.Get(SettingKeys.FullBackupIntervalDays), out var d) ? d : 7, 1, 90);
            if (now - ParseUtc(await settings.Get(SettingKeys.FullBackupLastAt)) >= TimeSpan.FromDays(days))
            {
                var info = await backup.Create(full: true);
                backup.Prune(Math.Clamp(int.TryParse(await settings.Get(SettingKeys.FullBackupKeep), out var k) ? k : 4, 1, 52), full: true);
                await settings.Set(SettingKeys.FullBackupLastAt, now.ToString("O"));
                audit.Log("backup.auto_full", info.Name, $"{info.Bytes / 1024} KB (full, incl. app)");
                log.LogInformation("Automatic FULL package created: {Name} ({Bytes} bytes)", info.Name, info.Bytes);
                changed = true;
            }
        }

        if (changed) await db.SaveChangesAsync();
    }
}
