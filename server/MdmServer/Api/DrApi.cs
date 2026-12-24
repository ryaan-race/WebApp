using MdmServer.Data;
using MdmServer.Services;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Api;

/// <summary>
/// Disaster recovery: create and download portable backup packages, and configure
/// automatic backups. Admin-only — a package contains the database and secrets.
/// </summary>
public static class DrApi
{
    public record DrSettingsRequest(bool Enabled, int? IntervalHours, int? Retention,
        bool? FullEnabled, int? FullIntervalDays, int? FullKeep);
    public record RetentionRequest(bool Enabled, int? Days);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/dr").RequireAuthorization(Roles.Admin);

        g.MapGet("/status", async (MdmDb db, BackupService backup, SettingsStore s) =>
        {
            var list = backup.List().ToList();
            return new
            {
                provider = backup.Provider,
                autoEnabled = await s.Get(SettingKeys.BackupEnabled) == "1",
                intervalHours = int.TryParse(await s.Get(SettingKeys.BackupIntervalHours), out var h) ? h : 24,
                retention = int.TryParse(await s.Get(SettingKeys.BackupRetention), out var r) ? r : 7,
                lastAutoAt = await s.Get(SettingKeys.BackupLastAt),
                fullEnabled = await s.Get(SettingKeys.FullBackupEnabled) == "1",
                fullIntervalDays = int.TryParse(await s.Get(SettingKeys.FullBackupIntervalDays), out var fd) ? fd : 7,
                fullKeep = int.TryParse(await s.Get(SettingKeys.FullBackupKeep), out var fk) ? fk : 4,
                fullLastAt = await s.Get(SettingKeys.FullBackupLastAt),
                counts = new
                {
                    devices = await db.Devices.CountAsync(),
                    users = await db.Users.CountAsync(),
                    policies = await db.Policies.CountAsync(),
                },
                databaseBytes = DbSize(db, backup.Provider),
                backups = list.Select(b => new { b.Name, b.Bytes, b.CreatedAt }),
            };
        });

        g.MapPost("/backup", async (BackupService backup, Audit audit, MdmDb db, bool? full) =>
        {
            var info = await backup.Create(full == true);
            audit.Log("backup.created", info.Name, $"{info.Bytes / 1024} KB{(full == true ? " (full, incl. app)" : "")}");
            await db.SaveChangesAsync();
            return Results.Ok(new { info.Name, info.Bytes, info.CreatedAt });
        });

        g.MapGet("/backup/{name}", (string name, BackupService backup) =>
        {
            var path = backup.PathOf(name);
            return path == null ? Results.NotFound() : Results.File(path, "application/zip", name);
        });

        g.MapDelete("/backup/{name}", async (string name, BackupService backup, Audit audit, MdmDb db) =>
        {
            var path = backup.PathOf(name);
            if (path == null) return Results.NotFound();
            File.Delete(path);
            audit.Log("backup.deleted", name);
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        g.MapPut("/settings", async (DrSettingsRequest req, SettingsStore s, Audit audit, MdmDb db) =>
        {
            await s.Set(SettingKeys.BackupEnabled, req.Enabled ? "1" : null);
            await s.Set(SettingKeys.BackupIntervalHours, Math.Clamp(req.IntervalHours ?? 24, 1, 24 * 30).ToString());
            await s.Set(SettingKeys.BackupRetention, Math.Clamp(req.Retention ?? 7, 1, 365).ToString());
            await s.Set(SettingKeys.FullBackupEnabled, req.FullEnabled == true ? "1" : null);
            await s.Set(SettingKeys.FullBackupIntervalDays, Math.Clamp(req.FullIntervalDays ?? 7, 1, 90).ToString());
            await s.Set(SettingKeys.FullBackupKeep, Math.Clamp(req.FullKeep ?? 4, 1, 52).ToString());
            audit.Log("backup.settings", null, (req.Enabled ? $"auto on, every {req.IntervalHours ?? 24}h, keep {req.Retention ?? 7}" : "auto off")
                + (req.FullEnabled == true ? $"; full every {req.FullIntervalDays ?? 7}d, keep {req.FullKeep ?? 4}" : "; full off"));
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        // ---- Data retention (auto-pruning of old history) ----
        g.MapGet("/retention", async (SettingsStore s, RetentionPruner pruner) => new
        {
            enabled = await s.Get(SettingKeys.RetentionEnabled) == "1",
            days = await pruner.Days(),
            lastRunAt = await s.Get(SettingKeys.RetentionLastAt),
            defaultDays = RetentionPruner.DefaultDays,
        });

        g.MapPut("/retention", async (RetentionRequest req, SettingsStore s, Audit audit, MdmDb db) =>
        {
            var days = Math.Clamp(req.Days ?? RetentionPruner.DefaultDays, 7, 3650);
            await s.Set(SettingKeys.RetentionEnabled, req.Enabled ? "1" : null);
            await s.Set(SettingKeys.RetentionDays, days.ToString());
            audit.Log("retention.settings", null, req.Enabled ? $"on, keep {days} days" : "off");
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        g.MapPost("/retention/run", async (RetentionPruner pruner, SettingsStore s, Audit audit, MdmDb db) =>
        {
            var (total, byTable) = await pruner.Prune();
            await s.Set(SettingKeys.RetentionLastAt, DateTime.UtcNow.ToString("O"));
            audit.Log("retention.pruned", null, $"{total} rows");
            await db.SaveChangesAsync();
            return Results.Ok(new { total, byTable });
        });
    }

    static long DbSize(MdmDb db, string provider)
    {
        if (provider != "sqlite") return 0;
        try
        {
            var cs = db.Database.GetConnectionString();
            var path = cs?.Split("Data Source=", 2).ElementAtOrDefault(1)?.Split(';')[0]?.Trim();
            return path != null && File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch { return 0; }
    }
}
