using System.Collections.Concurrent;
using MdmServer.Api;
using MdmServer.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>
/// "Forgot password" by email. The link holds a signed, encrypted note of the user, their current password stamp and
/// their email. So it ends after 30 minutes, after one use (the stamp changes), and when an admin changes either.
/// Nothing is stored. A reset never turns off two-factor sign-in.
/// </summary>
public class PasswordResets(IDataProtectionProvider dp, IServiceScopeFactory scopes, ILogger<PasswordResets> log)
{
    public const int Minutes = 30;
    const int MaxPerHour = 3;
    readonly ITimeLimitedDataProtector protector = dp.CreateProtector("console.password-reset.v1").ToTimeLimitedDataProtector();
    readonly ConcurrentDictionary<int, List<DateTime>> sent = new();

    /// <summary>What is still missing before links can be sent, or null when ready. The address must be configured:
    /// the Host header of a request must never decide where a reset link points.</summary>
    public static async Task<string?> Missing(SettingsStore s, IConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(await s.Get(SettingKeys.SmtpHost)) || string.IsNullOrWhiteSpace(await s.Get(SettingKeys.SmtpFrom))) return "email";
        return await Address(s, config) == null ? "url" : null;
    }

    static async Task<string?> Address(SettingsStore s, IConfiguration config)
    {
        var url = await s.Get(SettingKeys.PublicBaseUrl);
        if (string.IsNullOrWhiteSpace(url)) url = config["Mdm:PublicBaseUrl"];
        return string.IsNullOrWhiteSpace(url) ? null : url.TrimEnd('/');
    }

    static string Payload(AdminUser u) => $"{u.Id}|{AuthApi.Stamp(u)}|{Security.Sha256Hex(u.Email ?? "")[..16]}";

    /// <summary>The user a link belongs to, or null when the link is wrong, old, used, or no longer allowed.</summary>
    public async Task<AdminUser?> Find(string? token, MdmDb db)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2000) return null;
        string note;
        try { note = protector.Unprotect(token); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
        if (!int.TryParse(note.Split('|')[0], out var id)) return null;
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        return u is { Disabled: false } && Payload(u) == note ? u : null;
    }

    bool Allow(int userId)
    {
        var times = sent.GetOrAdd(userId, _ => new());
        lock (times)
        {
            times.RemoveAll(t => t < DateTime.UtcNow.AddHours(-1));
            if (times.Count >= MaxPerHour) return false;
            times.Add(DateTime.UtcNow);
            return true;
        }
    }

    /// <summary>Works in the background, so neither the answer nor its timing tells a stranger which accounts exist.</summary>
    public void Request(string name, string? ip) => _ = Task.Run(async () =>
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MdmDb>();
            var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
            var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            if (await Missing(settings, config) != null) return;
            var url = await Address(settings, config);
            foreach (var u in await db.Users.Where(x => x.Username == name || x.Email == name).Take(5).ToListAsync())
            {
                // People created by Microsoft sign-in have no password here, and must not get one around it.
                if (u.Disabled || string.IsNullOrWhiteSpace(u.Email) || (u.Username == u.Email && AuthApi.SsoEnabled(config))) continue;
                if (!Allow(u.Id)) continue;
                var link = $"{url}/#/reset?t={protector.Protect(Payload(u), TimeSpan.FromMinutes(Minutes))}";
                string? error = null;
                try
                {
                    await Send(scope.ServiceProvider, u, "Set a new password", "Password reset",
                        [$"Hello {u.DisplayName},", $"Someone asked for a new password for the account {u.Username}. Press the button to choose one. The link works once, for {Minutes} minutes.",
                         $"If this was not you, ignore this email. Your password stays the same.{(ip == null ? "" : $" The request came from {ip}.")}"], (link, "Choose a new password"));
                }
                catch (Exception e) { error = e.Message; log.LogWarning(e, "Password reset email failed"); }
                db.Audit.Add(new AuditEntry { Actor = u.Username, Ip = ip, Target = u.Username, Action = error == null ? "user.password_reset_sent" : "user.password_reset_email_failed", Details = error });
                await db.SaveChangesAsync();
            }
        }
        catch (Exception e) { log.LogWarning(e, "Password reset request failed"); }
    });

    /// <summary>Tells the owner that the password was changed, in case it was not them.</summary>
    public void Changed(AdminUser u, string? ip) => _ = Task.Run(async () =>
    {
        try
        {
            using var scope = scopes.CreateScope();
            await Send(scope.ServiceProvider, u, "Your password was changed", "Password changed",
                [$"Hello {u.DisplayName},", $"The password for the account {u.Username} was changed with a reset link{(ip == null ? "" : $" from {ip}")}. Every device that was signed in has been signed out.",
                 "If this was not you, tell another admin now, so they can turn the account off."], null);
        }
        catch (Exception e) { log.LogWarning(e, "Password changed email failed"); }
    });

    static async Task Send(IServiceProvider sp, AdminUser u, string subject, string subtitle, string[] lines, (string url, string label)? button)
    {
        var s = sp.GetRequiredService<SettingsStore>();
        var theme = HealthEmail.ThemeOf(await s.Get(SettingKeys.HealthEmailStyle));
        var brand = await s.Get(SettingKeys.BrandName) is { Length: > 0 } b ? b : "Prime Shield";
        const string accent = "#2563eb";
        var body = $@"<tr><td style=""padding:22px 26px 6px;color:{theme.Title};font-size:15px;line-height:1.6;"">{string.Concat(lines.Select(l => $@"<p style=""margin:0 0 14px;"">{System.Net.WebUtility.HtmlEncode(l)}</p>"))}</td></tr>";
        var html = HealthEmail.SharedShell(theme, accent, brand, subtitle, null, null, [], body,
            button is { } x ? HealthEmail.SharedCta(accent, x.url, x.label) : "", "Sent by " + System.Net.WebUtility.HtmlEncode(brand));
        var text = string.Join("\n\n", lines) + (button is { } y ? "\n\n" + y.url : "");
        var port = int.TryParse(await s.Get(SettingKeys.SmtpPort), out var p) ? p : 587;
        await Alerts.SendHtmlEmail((await s.Get(SettingKeys.SmtpHost))!, port, Alerts.WantSsl(port, await s.Get(SettingKeys.SmtpUseSsl) == "1"),
            await s.Get(SettingKeys.SmtpUser), await s.Get(SettingKeys.SmtpPassword), (await s.Get(SettingKeys.SmtpFrom))!, u.Email!, $"{brand}: {subject}", html, text);
    }
}
