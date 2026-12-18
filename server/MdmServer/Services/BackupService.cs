using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>
/// Builds a portable disaster-recovery package: a single .zip holding a consistent
/// database snapshot, all uploaded App_Data (agent APK, Firebase keys, app files),
/// the server config, a manifest and a step-by-step restore guide. The package can be
/// carried to a fresh server and restored with deploy/restore.sh.
/// </summary>
public class BackupService(StoragePaths paths, MdmDb db, IWebHostEnvironment env, IConfiguration config, SettingsStore settings)
{
    public string BackupDir => Path.Combine(paths.Root, "backups");
    public string Provider => (config["Mdm:DbProvider"] ?? "sqlite").Trim().ToLowerInvariant();

    public record BackupInfo(string Name, long Bytes, DateTime CreatedAt);

    public IEnumerable<BackupInfo> List()
    {
        if (!Directory.Exists(BackupDir)) return Enumerable.Empty<BackupInfo>();
        return new DirectoryInfo(BackupDir).GetFiles("mdm-backup-*.zip")
            .OrderByDescending(f => f.CreationTimeUtc)
            .Select(f => new BackupInfo(f.Name, f.Length, f.CreationTimeUtc));
    }

    public string? PathOf(string name)
    {
        // Guard against path traversal — only plain backup file names in BackupDir.
        if (name.Contains('/') || name.Contains('\\') || name.Contains("..") || !name.EndsWith(".zip")) return null;
        var p = Path.Combine(BackupDir, name);
        return File.Exists(p) ? p : null;
    }

    public async Task<BackupInfo> Create()
    {
        Directory.CreateDirectory(BackupDir);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var zipPath = Path.Combine(BackupDir, $"mdm-backup-{stamp}.zip");
        var org = await settings.Get(SettingKeys.OrganizationName);

        string? snapshot = null;
        try
        {
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                // 1) Database — a clean, consistent snapshot.
                if (Provider == "sqlite")
                {
                    snapshot = Path.Combine(BackupDir, $".snap-{stamp}.db");
                    await db.Database.ExecuteSqlRawAsync($"VACUUM INTO '{snapshot.Replace("'", "''")}'");
                    zip.CreateEntryFromFile(snapshot, "data/mdm.db");
                }
                // (For PostgreSQL the database is external; RESTORE.md explains pg_dump/pg_restore.)

                // 2) All uploaded files under the data dir (agent APK, Firebase keys, app files),
                //    skipping the backups folder and the live SQLite files.
                foreach (var file in Directory.EnumerateFiles(paths.Root, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(paths.Root, file).Replace('\\', '/');
                    if (rel.StartsWith("backups/")) continue;
                    if (rel is "mdm.db" or "mdm.db-wal" or "mdm.db-shm") continue;
                    zip.CreateEntryFromFile(file, "data/" + rel);
                }

                // 3) Server config (may hold SSO/SMTP secrets — the package is sensitive).
                var appsettings = Path.Combine(env.ContentRootPath, "appsettings.json");
                if (File.Exists(appsettings)) zip.CreateEntryFromFile(appsettings, "config/appsettings.json");

                // 4) Manifest + restore guide.
                var counts = new
                {
                    devices = await db.Devices.CountAsync(),
                    users = await db.Users.CountAsync(),
                    policies = await db.Policies.CountAsync(),
                    smartGroups = await db.SmartGroups.CountAsync(),
                };
                var manifest = new
                {
                    product = "WebApp MDM",
                    organization = org,
                    createdAt = DateTime.UtcNow,
                    dbProvider = Provider,
                    publicBaseUrl = await settings.Get(SettingKeys.PublicBaseUrl),
                    counts,
                    format = 1
                };
                await WriteText(zip, "manifest.json", JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
                await WriteText(zip, "RESTORE.md", RestoreGuide(org, Provider));
            }
        }
        finally
        {
            if (snapshot != null && File.Exists(snapshot)) File.Delete(snapshot);
        }
        var fi = new FileInfo(zipPath);
        return new BackupInfo(fi.Name, fi.Length, fi.CreationTimeUtc);
    }

    /// <summary>Delete backups beyond the newest <paramref name="keep"/>. Returns the number removed.</summary>
    public int Prune(int keep)
    {
        var old = List().Skip(Math.Max(1, keep)).ToList();
        foreach (var b in old)
        {
            var p = PathOf(b.Name);
            if (p != null) try { File.Delete(p); } catch { /* ignore */ }
        }
        return old.Count;
    }

    static async Task WriteText(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        await using var s = entry.Open();
        await s.WriteAsync(Encoding.UTF8.GetBytes(content));
    }

    static string RestoreGuide(string? org, string provider) => $$"""
# WebApp MDM — Disaster recovery package

Organization: {{org ?? "(not set)"}}
Database: {{provider}}

This archive restores the whole MDM console onto a fresh server.

## What is inside
- `data/` — the server's data directory: the database snapshot ({{(provider == "sqlite" ? "`mdm.db`" : "external — see below")}}),
  the uploaded Android agent APK, Firebase keys and any app files.
- `config/appsettings.json` — the server configuration (may contain SSO/SMTP secrets — keep this file private).
- `manifest.json` — what this backup contains and when it was taken.

## Restore onto a fresh server (SQLite — the default)
1. Build the new server exactly like the original:
   ```
   curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/<branch>/deploy/oracle-setup.sh | sudo bash -s -- <your-domain> <your-email>
   ```
   (Any Ubuntu host works — the filename says "oracle" but the script is generic.)
2. Copy this .zip to the new server (e.g. with `scp`).
3. Restore the data and config:
   ```
   curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/<branch>/deploy/restore.sh | sudo bash -s -- mdm-backup-XXXXXXXX-XXXXXX.zip
   ```
   This stops the service, replaces `/opt/mdm/data` with the backup's data, writes the saved
   config to `/opt/mdm/app/appsettings.restored.json` for you to review, then restarts.
4. Point your DNS A record for the domain at the new server's IP (cPanel Zone Editor).
5. Re-issue HTTPS on the new server (DNS must resolve to it first):
   ```
   sudo certbot --nginx -d <your-domain> --agree-tos -m <your-email> --redirect
   ```
6. Sign in and confirm devices, policies and settings are present. Phones keep working
   once the domain points at the new server — no re-enrollment needed.

## PostgreSQL databases
If this server uses PostgreSQL, the database is **not** in this archive (only files are).
Back it up and restore it with your own tooling:
```
pg_dump "<connection string>"  > mdm.sql      # on the old server
psql    "<connection string>"  < mdm.sql      # on the new server
```
Then restore `data/` and `config/` from this archive as above.

## Security
This package contains your database and secrets. Store it somewhere private and encrypted.
""";
}
