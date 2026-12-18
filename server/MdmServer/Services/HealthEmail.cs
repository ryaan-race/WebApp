using System.Net;
using System.Text;

namespace MdmServer.Services;

/// <summary>Renders a HealthMonitor.Snapshot into an HTML email (inline CSS, email-client safe)
/// plus a plain-text fallback. Note: email clients strip &lt;script&gt;, so there is no JavaScript —
/// the layout is table-based HTML with inline styles, which is what email actually supports.
/// Three selectable designs: "corporate" (light rows), "cards" (KPI banner + tiles), "midnight" (dark).</summary>
public static class HealthEmail
{
    public record Template(string Subject, string Title, string Intro, string Footer, string Accent, string Style);

    public const string StyleCorporate = "corporate";
    public const string StyleCards = "cards";
    public const string StyleMidnight = "midnight";
    public static readonly string[] Styles = { StyleCorporate, StyleCards, StyleMidnight };
    public static string NormalizeStyle(string? s) =>
        Styles.Contains((s ?? "").Trim().ToLowerInvariant()) ? s!.Trim().ToLowerInvariant() : StyleCorporate;

    public static Template Defaults(string org) => new(
        Subject: "[{status}] {org} system health — {time}",
        Title: "System health report",
        Intro: "Here is the scheduled status of your MDM server and the machine it runs on.",
        Footer: "Automated health digest from your MDM console. You are receiving this because health emails are enabled in Settings.",
        Accent: "#2563eb",
        Style: StyleCorporate);

    const string Font = "'Segoe UI',system-ui,-apple-system,Roboto,sans-serif";

    static (string label, string bg, string fg, string dot) Style(HealthMonitor.Level l) => l switch
    {
        HealthMonitor.Level.Bad => ("Needs attention", "#fdecea", "#c0362c", "#c0362c"),
        HealthMonitor.Level.Warn => ("Warning", "#fef3e6", "#b54708", "#e8912d"),
        _ => ("All good", "#e6f6ef", "#12805c", "#19a974"),
    };

    public static string Subject(Template t, HealthMonitor.Snapshot s) =>
        Apply(string.IsNullOrWhiteSpace(t.Subject) ? Defaults(s.Org).Subject : t.Subject, s);

    static string Apply(string tpl, HealthMonitor.Snapshot s)
    {
        var (label, _, _, _) = Style(s.Overall);
        return tpl.Replace("{status}", label)
                  .Replace("{org}", s.Org)
                  .Replace("{time}", s.At.ToString("yyyy-MM-dd HH:mm 'UTC'"));
    }

    /// <summary>Renders the email. <paramref name="logoUrl"/> is an absolute URL (email clients need one);
    /// <paramref name="companyName"/>, when set, is the brand name shown in the header instead of the org.</summary>
    public static string Html(Template t, HealthMonitor.Snapshot s, string? logoUrl = null, string? companyName = null)
    {
        var brand = string.IsNullOrWhiteSpace(companyName) ? s.Org : companyName!;
        return NormalizeStyle(t.Style) switch
        {
            StyleCards => RenderCards(t, s, logoUrl, brand),
            StyleMidnight => RenderMidnight(t, s, logoUrl, brand),
            _ => RenderCorporate(t, s, logoUrl, brand),
        };
    }

    static string LogoImg(string? logoUrl, int maxH = 40) =>
        string.IsNullOrWhiteSpace(logoUrl) ? "" :
        $@"<img src=""{E(logoUrl!)}"" alt="""" style=""display:block;max-height:{maxH}px;margin-bottom:12px;border:0;outline:none;"">";

    // ---------- Template 1: Corporate (light, accent header + dotted rows) ----------
    static string RenderCorporate(Template t, HealthMonitor.Snapshot s, string? logoUrl, string brand)
    {
        var accent = SafeColor(t.Accent, "#2563eb");
        var (overallLabel, overallBg, overallFg, _) = Style(s.Overall);
        var title = E(string.IsNullOrWhiteSpace(t.Title) ? "System health report" : t.Title);
        var intro = E(t.Intro ?? "");
        var footer = E(t.Footer ?? "");

        var rows = new StringBuilder();
        foreach (var c in s.Checks)
        {
            var (_, _, fg, dot) = Style(c.Level);
            rows.Append($@"
      <tr>
        <td style=""padding:12px 16px;border-bottom:1px solid #eef0f3;vertical-align:top;"">
          <span style=""display:inline-block;width:9px;height:9px;border-radius:50%;background:{dot};margin-right:9px;""></span>
          <span style=""font-weight:600;color:#1c2430;"">{E(c.Label)}</span>
          {(c.Note != null ? $@"<div style=""margin-left:18px;color:#667085;font-size:12px;"">{E(c.Note)}</div>" : "")}
        </td>
        <td style=""padding:12px 16px;border-bottom:1px solid #eef0f3;text-align:right;white-space:nowrap;font-weight:600;color:{fg};"">{E(c.Value)}</td>
      </tr>");
        }

        var console = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" : $@"
      <tr><td colspan=""2"" style=""padding:18px 16px;text-align:center;"">
        <a href=""{E(s.BaseUrl!)}"" style=""display:inline-block;background:{accent};color:#ffffff;text-decoration:none;font-weight:600;padding:11px 22px;border-radius:8px;"">Open the console</a>
      </td></tr>";

        return $@"<!doctype html>
<html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;background:#f5f6f8;font-family:{Font};color:#1c2430;"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f5f6f8;padding:24px 12px;"">
    <tr><td align=""center"">
      <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;background:#ffffff;border:1px solid #e3e6eb;border-radius:12px;overflow:hidden;"">
        <tr><td style=""background:{accent};padding:22px 24px;"">
          {LogoImg(logoUrl)}
          <div style=""color:#ffffff;font-size:18px;font-weight:700;"">{E(brand)}</div>
          <div style=""color:rgba(255,255,255,.85);font-size:13px;margin-top:2px;"">{title}</div>
        </td></tr>
        <tr><td style=""padding:20px 24px 8px;"">
          <table role=""presentation"" width=""100%""><tr>
            <td style=""vertical-align:middle;"">
              <span style=""display:inline-block;background:{overallBg};color:{overallFg};font-weight:700;font-size:13px;padding:6px 12px;border-radius:999px;"">{overallLabel}</span>
            </td>
            <td style=""text-align:right;color:#667085;font-size:12px;vertical-align:middle;"">{s.At:yyyy-MM-dd HH:mm} UTC</td>
          </tr></table>
          {(intro.Length > 0 ? $@"<p style=""color:#475467;font-size:14px;line-height:1.5;margin:14px 0 0;"">{intro}</p>" : "")}
        </td></tr>
        <tr><td style=""padding:12px 8px 0;"">
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border-collapse:collapse;"">
            {rows}
            {console}
          </table>
        </td></tr>
        <tr><td style=""padding:16px 24px 24px;color:#98a2b3;font-size:11px;line-height:1.5;border-top:1px solid #eef0f3;"">{footer}</td></tr>
      </table>
    </td></tr>
  </table>
</body></html>";
    }

    // ---------- Template 2: Dashboard cards (light, KPI banner + tiles) ----------
    static string RenderCards(Template t, HealthMonitor.Snapshot s, string? logoUrl, string brand)
    {
        var accent = SafeColor(t.Accent, "#2563eb");
        var (overallLabel, _, _, _) = Style(s.Overall);
        var title = E(string.IsNullOrWhiteSpace(t.Title) ? "System health report" : t.Title);
        var footer = E(t.Footer ?? "");
        var okCount = s.Checks.Count(c => c.Level == HealthMonitor.Level.Ok);
        var issueCount = s.Checks.Count - okCount;

        var tiles = new List<string>();
        foreach (var c in s.Checks)
        {
            var (_, _, fg, dot) = Style(c.Level);
            tiles.Add($@"<td width=""50%"" style=""padding:7px;vertical-align:top;"">
      <table role=""presentation"" width=""100%"" style=""background:#fff;border:1px solid #e7eaef;border-left:4px solid {dot};border-radius:10px;""><tr><td style=""padding:13px 15px;"">
        <div style=""font-size:11px;text-transform:uppercase;letter-spacing:.04em;color:#8a94a6;font-weight:700;"">{E(c.Label)}</div>
        <div style=""font-size:19px;font-weight:700;color:{fg};margin:3px 0 2px;"">{E(c.Value)}</div>
        {(c.Note != null ? $@"<div style=""font-size:12px;color:#8a94a6;"">{E(c.Note)}</div>" : "")}
      </td></tr></table></td>");
        }
        var grid = new StringBuilder();
        for (var i = 0; i < tiles.Count; i += 2)
            grid.Append($@"<tr>{tiles[i]}{(i + 1 < tiles.Count ? tiles[i + 1] : @"<td width=""50%""></td>")}</tr>");

        var console = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" :
            $@"<a href=""{E(s.BaseUrl!)}"" style=""display:inline-block;background:{accent};color:#fff;text-decoration:none;font-weight:600;padding:11px 24px;border-radius:8px;"">Open the console</a>";

        return $@"<!doctype html>
<html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;background:#f0f2f6;font-family:{Font};color:#1c2430;"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f0f2f6;padding:24px 12px;""><tr><td align=""center"">
  <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;"">
    <tr><td style=""background:{accent};background:linear-gradient(135deg,{accent},#1e40af);padding:24px;border-radius:14px 14px 0 0;"">
      {LogoImg(logoUrl)}
      <table role=""presentation"" width=""100%""><tr>
        <td style=""vertical-align:middle;""><div style=""color:#fff;font-size:19px;font-weight:700;"">{E(brand)}</div>
            <div style=""color:rgba(255,255,255,.8);font-size:13px;margin-top:2px;"">{title} · {s.At:yyyy-MM-dd HH:mm} UTC</div></td>
        <td style=""text-align:right;vertical-align:middle;""><span style=""display:inline-block;background:rgba(255,255,255,.18);color:#fff;font-weight:700;font-size:13px;padding:7px 14px;border-radius:999px;"">{overallLabel}</span></td>
      </tr></table>
      <table role=""presentation"" width=""100%"" style=""margin-top:16px;""><tr>
        <td style=""text-align:center;""><div style=""color:#fff;font-size:22px;font-weight:800;"">{s.Checks.Count}</div><div style=""color:rgba(255,255,255,.75);font-size:11px;"">CHECKS</div></td>
        <td style=""text-align:center;""><div style=""color:#9ff5c8;font-size:22px;font-weight:800;"">{okCount}</div><div style=""color:rgba(255,255,255,.75);font-size:11px;"">HEALTHY</div></td>
        <td style=""text-align:center;""><div style=""color:#ffd79a;font-size:22px;font-weight:800;"">{issueCount}</div><div style=""color:rgba(255,255,255,.75);font-size:11px;"">TO WATCH</div></td>
      </tr></table>
    </td></tr>
    <tr><td style=""background:#f0f2f6;padding:10px 0 4px;"">
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"">{grid}</table>
    </td></tr>
    <tr><td style=""background:#fff;border:1px solid #e7eaef;border-radius:0 0 14px 14px;padding:18px 20px;text-align:center;"">
      {console}
      <div style=""color:#98a2b3;font-size:11px;margin-top:{(console.Length > 0 ? "14px" : "0")};line-height:1.5;"">{footer}</div>
    </td></tr>
  </table>
  </td></tr></table>
</body></html>";
    }

    // ---------- Template 3: Midnight (dark, modern) ----------
    static string RenderMidnight(Template t, HealthMonitor.Snapshot s, string? logoUrl, string brand)
    {
        var accent = SafeColor(t.Accent, "#6ea8fe");
        var (overallLabel, _, _, _) = Style(s.Overall);
        var title = E(string.IsNullOrWhiteSpace(t.Title) ? "System health report" : t.Title);
        var footer = E(t.Footer ?? "");
        var okCount = s.Checks.Count(c => c.Level == HealthMonitor.Level.Ok);
        var issueCount = s.Checks.Count - okCount;

        string Fg(HealthMonitor.Level l) => l switch
        {
            HealthMonitor.Level.Bad => "#f87171",
            HealthMonitor.Level.Warn => "#fbbf24",
            _ => "#4ade80"
        };

        var rows = new StringBuilder();
        foreach (var c in s.Checks)
        {
            var fg = Fg(c.Level);
            rows.Append($@"
      <tr>
        <td style=""padding:13px 20px;border-bottom:1px solid #1e2636;vertical-align:top;"">
          <span style=""display:inline-block;width:8px;height:8px;border-radius:50%;background:{fg};margin-right:10px;""></span>
          <span style=""font-weight:600;color:#e7ecf3;"">{E(c.Label)}</span>
          {(c.Note != null ? $@"<div style=""margin-left:18px;color:#8893a7;font-size:12px;"">{E(c.Note)}</div>" : "")}
        </td>
        <td style=""padding:13px 20px;border-bottom:1px solid #1e2636;text-align:right;white-space:nowrap;font-weight:700;color:{fg};"">{E(c.Value)}</td>
      </tr>");
        }

        var console = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" :
            $@"<a href=""{E(s.BaseUrl!)}"" style=""display:inline-block;background:{accent};color:#0b0f17;text-decoration:none;font-weight:700;padding:11px 24px;border-radius:8px;"">Open the console</a>";

        return $@"<!doctype html>
<html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;background:#0b0f17;font-family:{Font};color:#e7ecf3;"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#0b0f17;padding:24px 12px;""><tr><td align=""center"">
  <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;background:#121826;border:1px solid #1e2636;border-radius:14px;overflow:hidden;"">
    <tr><td style=""padding:24px 24px 18px;border-bottom:1px solid #1e2636;"">
      {LogoImg(logoUrl)}
      <table role=""presentation"" width=""100%""><tr>
        <td style=""vertical-align:middle;""><div style=""color:#fff;font-size:19px;font-weight:700;"">{E(brand)}</div>
            <div style=""color:#8893a7;font-size:13px;margin-top:2px;"">{title} · {s.At:yyyy-MM-dd HH:mm} UTC</div></td>
        <td style=""text-align:right;vertical-align:middle;""><span style=""display:inline-block;background:rgba(110,168,254,.15);color:{accent};font-weight:700;font-size:13px;padding:7px 14px;border-radius:999px;border:1px solid rgba(110,168,254,.3);"">{overallLabel}</span></td>
      </tr></table>
      <table role=""presentation"" width=""100%"" style=""margin-top:18px;""><tr>
        <td style=""text-align:center;""><div style=""color:#fff;font-size:24px;font-weight:800;"">{s.Checks.Count}</div><div style=""color:#8893a7;font-size:11px;letter-spacing:.05em;"">CHECKS</div></td>
        <td style=""text-align:center;""><div style=""color:#4ade80;font-size:24px;font-weight:800;"">{okCount}</div><div style=""color:#8893a7;font-size:11px;letter-spacing:.05em;"">HEALTHY</div></td>
        <td style=""text-align:center;""><div style=""color:#fbbf24;font-size:24px;font-weight:800;"">{issueCount}</div><div style=""color:#8893a7;font-size:11px;letter-spacing:.05em;"">TO WATCH</div></td>
      </tr></table>
    </td></tr>
    <tr><td><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border-collapse:collapse;"">{rows}</table></td></tr>
    <tr><td style=""padding:20px 24px;text-align:center;"">
      {console}
      <div style=""color:#5c6680;font-size:11px;margin-top:{(console.Length > 0 ? "16px" : "0")};line-height:1.5;"">{footer}</div>
    </td></tr>
  </table>
  </td></tr></table>
</body></html>";
    }

    public static string Text(HealthMonitor.Snapshot s)
    {
        var (label, _, _, _) = Style(s.Overall);
        var sb = new StringBuilder();
        sb.AppendLine($"{s.Org} system health — {label}");
        sb.AppendLine($"{s.At:yyyy-MM-dd HH:mm} UTC");
        sb.AppendLine();
        foreach (var c in s.Checks)
            sb.AppendLine($"- {c.Label}: {c.Value}{(c.Note != null ? $" ({c.Note})" : "")}");
        if (!string.IsNullOrWhiteSpace(s.BaseUrl)) { sb.AppendLine(); sb.AppendLine(s.BaseUrl); }
        return sb.ToString();
    }

    static string E(string s) => WebUtility.HtmlEncode(s);
    static string SafeColor(string? c, string fallback) =>
        !string.IsNullOrWhiteSpace(c) && System.Text.RegularExpressions.Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$") ? c : fallback;
}
