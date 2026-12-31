using System.Diagnostics;
using System.Globalization;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>Collects a point-in-time health snapshot of the app + the box it runs on, and
/// renders it as an HTML email. Everything is read locally (no external cloud APIs).</summary>
public class HealthMonitor(MdmDb db, StoragePaths paths, SettingsStore settings, IConfiguration config)
{
    public enum Level { Ok, Warn, Bad }

    public record Check(string Label, Level Level, string Value, string? Note = null);

    public record Snapshot(Level Overall, List<Check> Checks, DateTime At, string Org, string? BaseUrl);

    static readonly DateTime Started = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    public async Task<Snapshot> Collect()
    {
        var checks = new List<Check>();

        // --- Application ---
        var up = DateTime.UtcNow - Started;
        checks.Add(new Check("Application", Level.Ok, "Running", $"Up {Humanize(up)}"));

        var proc = Process.GetCurrentProcess();
        var procMb = proc.WorkingSet64 / 1_000_000;
        checks.Add(new Check("App memory", Level.Ok, $"{procMb} MB", "Current working set"));

        // --- Database ---
        try
        {
            var devices = await db.Devices.CountAsync();
            var online = await db.Devices.CountAsync(d => d.LastSeenAt != null &&
                d.LastSeenAt > DateTime.UtcNow.AddSeconds(-Math.Max(180, 180)));
            var dbPath = Path.Combine(paths.Root, "mdm.db");
            var dbMb = File.Exists(dbPath) ? File.GetLastWriteTimeUtc(dbPath) == default ? 0 : new FileInfo(dbPath).Length / 1_000_000.0 : 0;
            var provider = (config["Mdm:DbProvider"] ?? "sqlite").ToLowerInvariant();
            checks.Add(new Check("Database", Level.Ok, "Reachable",
                provider == "postgres" ? "PostgreSQL" : $"SQLite, {dbMb:0.0} MB"));
            checks.Add(new Check("Devices enrolled", Level.Ok, devices.ToString(), $"{online} seen recently"));
        }
        catch (Exception e)
        {
            checks.Add(new Check("Database", Level.Bad, "Unreachable", e.Message));
        }

        // --- Disk (data drive) ---
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(paths.Root)!);
            if (drive.IsReady)
            {
                var total = drive.TotalSize;
                var free = drive.AvailableFreeSpace;
                var usedPct = total > 0 ? (int)Math.Round((total - free) * 100.0 / total) : 0;
                var lvl = usedPct >= 90 ? Level.Bad : usedPct >= 80 ? Level.Warn : Level.Ok;
                checks.Add(new Check("Disk storage", lvl, $"{usedPct}% used", $"{Gb(free)} free of {Gb(total)}"));
            }
        }
        catch { /* best effort */ }

        // --- System memory (Linux /proc/meminfo) ---
        var mem = ReadMemInfo();
        if (mem is var (memTotal, memAvail) && memTotal > 0)
        {
            var usedPct = (int)Math.Round((memTotal - memAvail) * 100.0 / memTotal);
            var lvl = usedPct >= 92 ? Level.Bad : usedPct >= 85 ? Level.Warn : Level.Ok;
            checks.Add(new Check("Server memory", lvl, $"{usedPct}% used", $"{Mb(memAvail)} free of {Mb(memTotal)}"));
        }

        // --- CPU load (Linux /proc/loadavg) ---
        var load = ReadLoadAvg();
        if (load is { } l1)
        {
            var cores = Environment.ProcessorCount;
            var ratio = cores > 0 ? l1 / cores : l1;
            var lvl = ratio >= 2 ? Level.Bad : ratio >= 1 ? Level.Warn : Level.Ok;
            checks.Add(new Check("CPU load", lvl, l1.ToString("0.00", CultureInfo.InvariantCulture), $"1-min avg over {cores} core(s)"));
        }

        // --- Backups ---
        try
        {
            var dir = Path.Combine(paths.Root, "backups");
            var autoOn = await settings.Get(SettingKeys.BackupEnabled) == "1";
            var newest = Directory.Exists(dir)
                ? new DirectoryInfo(dir).GetFiles("*.zip").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
                : null;
            if (newest != null)
            {
                var age = DateTime.UtcNow - newest.LastWriteTimeUtc;
                var lvl = age > TimeSpan.FromHours(48) ? Level.Warn : Level.Ok;
                checks.Add(new Check("Backups", lvl, autoOn ? "Automatic on" : "Manual only", $"Latest {Humanize(age)} ago"));
            }
            else
            {
                checks.Add(new Check("Backups", Level.Warn, autoOn ? "Automatic on" : "None yet",
                    autoOn ? "No package written yet" : "Turn on automatic backups"));
            }
        }
        catch { /* best effort */ }

        // --- Off-site copy (written by /opt/mdm/offsite-backup.sh after each run; absent when that is not set up) ---
        try
        {
            var file = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths.Root))!, "offsite-status.json");
            if (File.Exists(file))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(file));
                var age = DateTime.UtcNow - doc.RootElement.GetProperty("at").GetDateTime().ToUniversalTime();
                var ok = doc.RootElement.GetProperty("ok").GetBoolean();
                checks.Add(!ok
                    ? new Check("Off-site backup", Level.Bad, "Failed", $"{doc.RootElement.GetProperty("message").GetString()} ({Humanize(age)} ago)")
                    : age > TimeSpan.FromHours(48)
                        ? new Check("Off-site backup", Level.Warn, "Not running", $"Last copy {Humanize(age)} ago")
                        : new Check("Off-site backup", Level.Ok, doc.RootElement.GetProperty("encrypted").GetBoolean() ? "Copied, encrypted" : "Copied, not encrypted", $"Latest {Humanize(age)} ago"));
            }
        }
        catch { /* best effort */ }

        // --- TLS certificate (best effort; the app may not be able to read it) ---
        try
        {
            var baseUrl = await settings.Get(SettingKeys.PublicBaseUrl);
            var hostName = baseUrl != null && Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) ? u.Host : null;
            var certPath = hostName != null ? $"/etc/letsencrypt/live/{hostName}/cert.pem" : null;
            if (certPath != null && File.Exists(certPath))
            {
                var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPemFile(certPath);
                var days = (int)(cert.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays;
                var lvl = days <= 7 ? Level.Bad : days <= 21 ? Level.Warn : Level.Ok;
                checks.Add(new Check("TLS certificate", lvl, $"{days} days left", $"Expires {cert.NotAfter:yyyy-MM-dd}"));
            }
        }
        catch { /* best effort — cert often unreadable by the app user */ }

        var overall = checks.Aggregate(Level.Ok, (acc, c) => (Level)Math.Max((int)acc, (int)c.Level));
        var org = await settings.Get(SettingKeys.OrganizationName) ?? "Prime Shield";
        var url = await settings.Get(SettingKeys.PublicBaseUrl);
        return new Snapshot(overall, checks, DateTime.UtcNow, org, url);
    }

    // ---------- helpers ----------
    static (long total, long avail) ReadMemInfo()
    {
        try
        {
            if (!File.Exists("/proc/meminfo")) return (0, 0);
            long total = 0, avail = 0;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:")) total = ParseKb(line) * 1024;
                else if (line.StartsWith("MemAvailable:")) avail = ParseKb(line) * 1024;
                if (total > 0 && avail > 0) break;
            }
            return (total, avail);
        }
        catch { return (0, 0); }
    }

    static long ParseKb(string line)
    {
        var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out var v) ? v : 0;
    }

    static double? ReadLoadAvg()
    {
        try
        {
            if (!File.Exists("/proc/loadavg")) return null;
            var first = File.ReadAllText("/proc/loadavg").Split(' ')[0];
            return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        }
        catch { return null; }
    }

    static string Humanize(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" :
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" :
        t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m" : $"{(int)t.TotalSeconds}s";

    static string Gb(long b) => $"{b / 1_000_000_000.0:0.0} GB";
    static string Mb(long b) => $"{b / 1_000_000.0:0} MB";
}
