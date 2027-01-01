using System.Security.Claims;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

public class StoragePaths
{
    public string Root { get; }
    public string Apps => Path.Combine(Root, "apps");
    public string Files => Path.Combine(Root, "files");
    public string AgentApk => Path.Combine(Root, "agent", "agent.apk");
    public string FirebaseDir => Path.Combine(Root, "firebase");
    public string FirebaseServiceAccount => Path.Combine(FirebaseDir, "service-account.json");
    public string FirebaseClientConfig => Path.Combine(FirebaseDir, "google-services.json");
    public string BrandLogo => Path.Combine(Root, "brand", "logo.png");

    public StoragePaths(IConfiguration config, IWebHostEnvironment env)
    {
        var configured = config["Mdm:DataDirectory"];
        Root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(env.ContentRootPath, "App_Data")
            : Path.GetFullPath(configured);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Apps);
        Directory.CreateDirectory(Files);
        Directory.CreateDirectory(Path.GetDirectoryName(AgentApk)!);
        Directory.CreateDirectory(FirebaseDir);
        Directory.CreateDirectory(Path.GetDirectoryName(BrandLogo)!);
    }
}

public class Audit(MdmDb db, IHttpContextAccessor http)
{
    public void Log(string action, string? target = null, string? details = null, string? actor = null)
    {
        var ctx = http.HttpContext;
        db.Audit.Add(new AuditEntry
        {
            Action = action,
            Target = target,
            Details = details,
            Actor = actor ?? ctx?.User.Identity?.Name ?? "system",
            Ip = ctx?.Connection.RemoteIpAddress?.ToString()
        });
    }
}

public class SettingsStore(MdmDb db, SecretProtector secrets)
{
    // Settings whose values are encrypted at rest (transparently decrypted on read).
    private static readonly HashSet<string> SecretKeys = new(StringComparer.Ordinal)
    {
        SettingKeys.SmtpPassword,
    };

    public async Task<string?> Get(string key)
    {
        var v = (await db.Settings.FindAsync(key))?.Value;
        if (v != null && SecretKeys.Contains(key)) return secrets.Unprotect(v);
        return v;
    }

    public async Task Set(string key, string? value)
    {
        if (value != null && SecretKeys.Contains(key)) value = secrets.Protect(value);
        var s = await db.Settings.FindAsync(key);
        if (s == null) db.Settings.Add(new Setting { Key = key, Value = value });
        else s.Value = value;
    }
}

public static class SettingKeys
{
    public const string OrganizationName = "OrganizationName";
    public const string PublicBaseUrl = "PublicBaseUrl";
    public const string AgentApkSha256 = "AgentApkSha256";
    public const string AgentApkSignatureChecksum = "AgentApkSignatureChecksum";
    public const string AgentApkVersion = "AgentApkVersion";
    public const string AgentApkUploadedAt = "AgentApkUploadedAt";
    // Staged rollout of the agent APK (Feature 7). Stage is "staged" (only test devices update) or "all".
    public const string AgentRolloutStage = "AgentRolloutStage";
    public const string AgentRolloutTestDeviceIds = "AgentRolloutTestDeviceIds"; // comma-separated device GUIDs
    public const string AgentRolloutStagedVersion = "AgentRolloutStagedVersion"; // the version the current stage applies to
    public const string WebhookUrl = "WebhookUrl";
    public const string WebhookType = "WebhookType"; // generic | slack | teams
    public const string AlertMinSeverity = "AlertMinSeverity"; // info | warning | critical
    public const string SmtpHost = "SmtpHost";
    public const string SmtpPort = "SmtpPort";
    public const string SmtpUser = "SmtpUser";
    public const string SmtpPassword = "SmtpPassword";
    public const string SmtpFrom = "SmtpFrom";
    public const string SmtpTo = "SmtpTo";
    public const string SmtpUseSsl = "SmtpUseSsl"; // "1" to force implicit SSL
    public const string SiemWebhookUrl = "SiemWebhookUrl";   // audit events POSTed here
    public const string SiemCursor = "SiemCursor";           // last audit Id forwarded
    public const string BackupEnabled = "BackupEnabled";         // "1" = automatic backups on
    public const string BackupIntervalHours = "BackupIntervalHours"; // how often auto-backups run
    public const string BackupRetention = "BackupRetention";     // how many backups to keep
    public const string BackupLastAt = "BackupLastAt";           // UTC of the last automatic backup
    public const string BrandName = "BrandName";                 // console display name (defaults to "Prime Shield")
    public const string BrandAccent = "BrandAccent";             // accent colour hex, e.g. #2563eb
    public const string BrandLogoAt = "BrandLogoAt";             // UTC a custom logo was uploaded (cache-buster; absent = none)
    public const string BrandLogoType = "BrandLogoType";         // uploaded logo's content type, e.g. image/png
    // --- System health email digest ---
    public const string HealthEmailEnabled = "HealthEmailEnabled";       // "1" = send the periodic health digest
    public const string HealthEmailTo = "HealthEmailTo";                 // recipient(s), comma-separated
    public const string HealthEmailIntervalHours = "HealthEmailIntervalHours"; // how often (default 6 -> 4/day)
    public const string HealthEmailLastAt = "HealthEmailLastAt";         // UTC of the last digest sent
    public const string HealthEmailSubject = "HealthEmailSubject";       // subject template (supports {status} {org} {time})
    public const string HealthEmailTitle = "HealthEmailTitle";           // heading shown inside the email
    public const string HealthEmailIntro = "HealthEmailIntro";           // intro paragraph
    public const string HealthEmailFooter = "HealthEmailFooter";         // footer line
    public const string HealthEmailAccent = "HealthEmailAccent";         // accent colour hex for the email
    public const string HealthEmailStyle = "HealthEmailStyle";           // email theme (all notification emails): light | dark
    // --- Company profile (shown in the console and on email templates) ---
    public const string CompanyName = "CompanyName";
    public const string CompanyAddress = "CompanyAddress";
    public const string CompanyPhone = "CompanyPhone";
    public const string CompanyEmail = "CompanyEmail";
    public const string CompanyWebsite = "CompanyWebsite";
    // --- IT contact for staff (shown on the device-use policy) ---
    public const string ItContactName = "ItContactName";
    public const string ItContactPhone = "ItContactPhone";
    public const string ItContactEmail = "ItContactEmail";
    // --- Data retention (auto-pruning of old history) ---
    public const string RetentionEnabled = "RetentionEnabled";   // "1" = prune old history automatically
    public const string RetentionDays = "RetentionDays";         // keep history this many days (default 90)
    public const string RetentionLastAt = "RetentionLastAt";     // UTC of the last prune run
    // --- Scheduled FULL deployable package (self-contained, incl. app binary) ---
    public const string FullBackupEnabled = "FullBackupEnabled";         // "1" = build full packages automatically
    public const string FullBackupIntervalDays = "FullBackupIntervalDays"; // how often (default 7)
    public const string FullBackupKeep = "FullBackupKeep";               // how many full packages to keep (default 4)
    public const string FullBackupLastAt = "FullBackupLastAt";           // UTC of the last automatic full package
    // --- Scheduled emailed fleet report ---
    public const string ReportEmailEnabled = "ReportEmailEnabled";       // "1" = email the fleet report on a schedule
    public const string ReportEmailTo = "ReportEmailTo";                 // recipient(s)
    public const string ReportEmailFrequency = "ReportEmailFrequency";   // daily | weekly
    public const string ReportEmailHour = "ReportEmailHour";             // hour of day (0-23, UTC)
    public const string ReportEmailDow = "ReportEmailDow";               // day of week for weekly (0=Sun .. 6=Sat)
    public const string ReportEmailLastAt = "ReportEmailLastAt";         // UTC of the last report sent
    // --- Alert digest email (daily summary of open alerts) ---
    public const string AlertDigestEnabled = "AlertDigestEnabled";       // "1" = email a daily alert summary
    public const string AlertDigestTo = "AlertDigestTo";                 // recipient(s)
    public const string AlertDigestHour = "AlertDigestHour";             // hour of day (0-23, UTC)
    public const string AlertDigestMinSeverity = "AlertDigestMinSeverity"; // info | warning | critical
    public const string AlertDigestSkipEmpty = "AlertDigestSkipEmpty";   // "1" = don't send when there are no open alerts
    public const string AlertDigestLastAt = "AlertDigestLastAt";         // UTC of the last digest sent
    // --- Low-battery alert ---
    public const string LowBatteryEnabled = "LowBatteryEnabled";   // "1" = raise an alert when battery is low
    public const string LowBatteryThreshold = "LowBatteryThreshold"; // percent (default 15)
    // --- Second-admin approval for risky actions ---
    public const string ApprovalsEnabled = "ApprovalsEnabled";     // "1" = erase/retire/broadcast need a second admin
}

public static class AgentInfo
{
    public const string PackageName = "com.webapp.mdmagent";
    public const string AdminComponent = PackageName + "/.AdminReceiver";
}

public static class HttpExtensions
{
    public static string UserName(this ClaimsPrincipal user) => user.Identity?.Name ?? "unknown";

    /// <summary>Sends a page from wwwroot. Link previews need full addresses, so {{BASE}} becomes the server address.</summary>
    public static async Task SendPage(this HttpContext ctx, string file)
    {
        var sp = ctx.RequestServices;
        var html = await File.ReadAllTextAsync(Path.Combine(sp.GetRequiredService<IWebHostEnvironment>().WebRootPath, file));
        var url = await ctx.BaseUrl(sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<IConfiguration>());
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.WriteAsync(html.Replace("{{BASE}}", System.Net.WebUtility.HtmlEncode(url)));
    }

    public static async Task<string> BaseUrl(this HttpContext ctx, SettingsStore settings, IConfiguration config)
    {
        var url = await settings.Get(SettingKeys.PublicBaseUrl);
        if (string.IsNullOrWhiteSpace(url)) url = config["Mdm:PublicBaseUrl"];
        if (string.IsNullOrWhiteSpace(url)) url = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.PathBase}";
        return url.TrimEnd('/');
    }
}
