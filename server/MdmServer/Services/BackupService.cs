using System.IO.Compression;
using System.Reflection;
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

    /// <summary>
    /// Build a backup package. When <paramref name="full"/> is true the running app binary is
    /// bundled too, so the package can be deployed on a fresh server with no internet access to
    /// GitHub (a "complete deployable package"). Otherwise the deploy scripts download the app.
    /// </summary>
    public async Task<BackupInfo> Create(bool full = false)
    {
        Directory.CreateDirectory(BackupDir);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var zipPath = Path.Combine(BackupDir, $"mdm-backup-{(full ? "full-" : "")}{stamp}.zip");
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

                // 4) Deploy scripts + DR guide, so the package carries everything needed to
                //    stand the console up on a fresh server without the source repo.
                foreach (var (res, name) in new[]
                {
                    ("deploy.deploy-from-backup.sh", "deploy/deploy-from-backup.sh"),
                    ("deploy.restore.sh", "deploy/restore.sh"),
                    ("deploy.upgrade.sh", "deploy/upgrade.sh"),
                    ("deploy.oracle-setup.sh", "deploy/oracle-setup.sh"),
                    ("deploy.offsite-backup.sh", "deploy/offsite-backup.sh"),
                    ("deploy.offsite-enable.sh", "deploy/offsite-enable.sh"),
                    ("docs.DISASTER-RECOVERY.md", "docs/DISASTER-RECOVERY.md"),
                })
                {
                    var text = ReadResource(res);
                    if (text != null) await WriteText(zip, name, text);
                }

                // 5) The app binary (only in a "full" package) — exact running version.
                long appBytes = 0;
                if (full)
                {
                    foreach (var file in Directory.EnumerateFiles(env.ContentRootPath, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(env.ContentRootPath, file).Replace('\\', '/');
                        // Skip config (captured separately) and any restore scratch files.
                        if (rel == "appsettings.json" || (rel.StartsWith("appsettings.") && rel.EndsWith(".json"))) continue;
                        zip.CreateEntryFromFile(file, "app/" + rel);
                        appBytes += new FileInfo(file).Length;
                    }
                }

                // 6) Manifest + guides.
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
                    appVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(),
                    includesApp = full,
                    appBytes,
                    dbProvider = Provider,
                    publicBaseUrl = await settings.Get(SettingKeys.PublicBaseUrl),
                    counts,
                    format = 2
                };
                await WriteText(zip, "manifest.json", JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
                await WriteText(zip, "DEPLOY.md", DeployGuide(org, Provider, full));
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

    internal static string? ReadResource(string logicalName)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream(logicalName);
        if (s == null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>True if a package name is a full (self-contained) package.</summary>
    public static bool IsFull(string name) => name.StartsWith("mdm-backup-full-", StringComparison.Ordinal);

    /// <summary>Delete backups beyond the newest <paramref name="keep"/>. Returns the number removed.
    /// When <paramref name="full"/> is set, only that category is considered, so full and regular
    /// packages never prune each other.</summary>
    public int Prune(int keep, bool? full = null)
    {
        var items = List();
        if (full == true) items = items.Where(b => IsFull(b.Name));
        else if (full == false) items = items.Where(b => !IsFull(b.Name));
        var old = items.Skip(Math.Max(1, keep)).ToList();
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

    static string DeployGuide(string? org, string provider, bool full) => $$"""
# WebApp MDM — Deploy this package on a fresh server

Organization: {{org ?? "(not set)"}}
Database: {{provider}}
App binary included: {{(full ? "YES — this package is fully self-contained" : "no — the deploy script downloads it")}}

This package contains everything to bring the whole Prime Shield console up on a new
Ubuntu 22.04 server: your data, your settings, the uploaded agent APK, and the
deploy scripts themselves (in `deploy/`). Enrolled phones keep working with no
re-enrollment, as long as the domain ends up pointing at the new server.

## Contents
- `data/`   — data directory: database snapshot{{(provider == "sqlite" ? " (`mdm.db`)" : " is external for PostgreSQL — see below")}}, agent APK, keys, uploads.
- `config/` — `appsettings.json` (may hold SSO/SMTP secrets — keep private).
- `deploy/` — all deploy scripts, including the one-shot `deploy-from-backup.sh`.
- `docs/`   — the full disaster-recovery guide.
{{(full ? "- `app/`    — the application binary (exact version that made this backup).\n" : "")}}- `manifest.json`, `DEPLOY.md` (this file), `RESTORE.md`.

## Turnkey deploy (recommended)
1. Create a fresh Ubuntu 22.04 server. Open ports 80 and 443 to the internet.
2. Point your domain's DNS A record at the new server's public IP.
3. Copy this package to the server and unzip it:
   ```
   unzip mdm-backup-*.zip -d mdm-package && cd mdm-package
   ```
4. Run the one-shot deploy (installs runtime, app, service, nginx, firewall,
   restores your data + config, then gets HTTPS):
   ```
   sudo bash deploy/deploy-from-backup.sh <your-domain> <your-email>
   ```
5. Open https://&lt;your-domain&gt;, sign in, and confirm devices, policies and
   settings are present. If you moved to a NEW domain, set
   Settings -> Public base URL to it.

{{(full ? "This package carries the app binary, so step 4 needs no access to GitHub." : "This package does not carry the app binary, so step 4 downloads it from GitHub. For a fully offline package, create a \"Complete deployable package\" from the Disaster recovery page.")}}

## PostgreSQL databases
The database is external and NOT in this archive. Dump/restore it yourself:
```
pg_dump "<connection string>" > mdm.sql      # old server
psql    "<connection string>" < mdm.sql      # new server
```
Then run the deploy script above to restore `data/` + `config/` and bring the app up.

## Security
This package contains your database and secrets. Store it privately and encrypted.
""";

    static string RestoreGuide(string? org, string provider) => $$"""
# WebApp MDM — Disaster recovery package

Organization: {{org ?? "(not set)"}}
Database: {{provider}}

This archive restores the whole Prime Shield console onto a fresh server.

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
