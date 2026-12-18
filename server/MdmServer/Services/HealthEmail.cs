using System.Net;
using System.Text;

namespace MdmServer.Services;

/// <summary>Renders a HealthMonitor.Snapshot into an HTML email (inline CSS, email-client safe)
/// plus a plain-text fallback. Note: email clients strip &lt;script&gt;, so there is no JavaScript —
/// the layout is table-based HTML with inline styles, which is what email actually supports.</summary>
public static class HealthEmail
{
    public record Template(string Subject, string Title, string Intro, string Footer, string Accent);

    public static Template Defaults(string org) => new(
        Subject: "[{status}] {org} system health — {time}",
        Title: "System health report",
        Intro: "Here is the scheduled status of your MDM server and the machine it runs on.",
        Footer: "Automated health digest from your MDM console. You are receiving this because health emails are enabled in Settings.",
        Accent: "#2563eb");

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

    public static string Html(Template t, HealthMonitor.Snapshot s)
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
<body style=""margin:0;background:#f5f6f8;font-family:'Segoe UI',system-ui,-apple-system,Roboto,sans-serif;color:#1c2430;"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f5f6f8;padding:24px 12px;"">
    <tr><td align=""center"">
      <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;background:#ffffff;border:1px solid #e3e6eb;border-radius:12px;overflow:hidden;"">
        <tr><td style=""background:{accent};padding:22px 24px;"">
          <div style=""color:#ffffff;font-size:18px;font-weight:700;"">{E(s.Org)}</div>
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
