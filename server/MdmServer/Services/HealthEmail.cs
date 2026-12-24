using System.Net;
using System.Text;

namespace MdmServer.Services;

/// <summary>Renders a HealthMonitor.Snapshot into a professional HTML email (inline CSS,
/// email-client safe — table layout, no JavaScript) plus a plain-text fallback.</summary>
public static class HealthEmail
{
    public record Template(string Subject, string Title, string Intro, string Footer, string Accent, string Style);

    // "Style" now selects the colour theme of the single professional design: light or dark.
    public const string StyleLight = "light";
    public const string StyleDark = "dark";
    public static readonly string[] Styles = { StyleLight, StyleDark };
    public static string NormalizeStyle(string? s)
    {
        var v = (s ?? "").Trim().ToLowerInvariant();
        if (v == StyleDark || v == "midnight") return StyleDark;
        return StyleLight; // light, corporate, cards, or anything else -> light
    }

    public static Template Defaults(string org) => new(
        Subject: "[{status}] {org} system health — {time}",
        Title: "System health report",
        Intro: "Here is the scheduled status of your MDM server and the machine it runs on.",
        Footer: "Automated health digest from your MDM console. You are receiving this because health emails are enabled in Settings.",
        Accent: "#2563eb",
        Style: StyleLight);

    const string Font = "-apple-system,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif";

    // ---------- Colour theme ----------
    public record Theme(
        string Page, string Card, string CardBorder, string Title, string Subtle, string Muted,
        string RowBorder, string RowLabel, string TileBg, string TileBorder, string LabelMuted, string KpiVal,
        string OkBg, string OkFg, string OkDot, string WarnBg, string WarnFg, string WarnDot,
        string BadBg, string BadFg, string BadDot, string InfoBg, string InfoFg, string InfoDot);

    public static readonly Theme Light = new(
        Page: "#eef1f6", Card: "#ffffff", CardBorder: "#e4e8ef", Title: "#1f2733", Subtle: "#667085", Muted: "#98a2b3",
        RowBorder: "#eef1f5", RowLabel: "#273040", TileBg: "#fbfcfe", TileBorder: "#e9edf3", LabelMuted: "#8a94a6", KpiVal: "#1f2733",
        OkBg: "#e7f7f0", OkFg: "#0f805c", OkDot: "#12a56e", WarnBg: "#fdf0e1", WarnFg: "#b76e00", WarnDot: "#e8912d",
        BadBg: "#fdecee", BadFg: "#c0362c", BadDot: "#d64545", InfoBg: "#e8efff", InfoFg: "#2563eb", InfoDot: "#2563eb");

    public static readonly Theme Dark = new(
        Page: "#0d1320", Card: "#161e2e", CardBorder: "#263149", Title: "#eef2f8", Subtle: "#9aa6ba", Muted: "#6f7c91",
        RowBorder: "#222d42", RowLabel: "#e3e9f2", TileBg: "#1b2434", TileBorder: "#2a3650", LabelMuted: "#8793a8", KpiVal: "#eef2f8",
        OkBg: "#10291e", OkFg: "#4ade9f", OkDot: "#2fcf90", WarnBg: "#2d2410", WarnFg: "#f0b454", WarnDot: "#e8912d",
        BadBg: "#2e1618", BadFg: "#f28b8b", BadDot: "#e05d5d", InfoBg: "#16233f", InfoFg: "#6ea8ff", InfoDot: "#6ea8ff");

    public static Theme ThemeOf(string? style) => NormalizeStyle(style) == StyleDark ? Dark : Light;

    static (string label, string bg, string fg, string dot) Status(HealthMonitor.Level l, Theme t) => l switch
    {
        HealthMonitor.Level.Bad => ("Needs attention", t.BadBg, t.BadFg, t.BadDot),
        HealthMonitor.Level.Warn => ("Warning", t.WarnBg, t.WarnFg, t.WarnDot),
        _ => ("All systems healthy", t.OkBg, t.OkFg, t.OkDot),
    };

    static string StatusLabel(HealthMonitor.Level l) => l switch
    {
        HealthMonitor.Level.Bad => "Needs attention",
        HealthMonitor.Level.Warn => "Warning",
        _ => "All systems healthy",
    };

    public static string Subject(Template t, HealthMonitor.Snapshot s) =>
        Apply(string.IsNullOrWhiteSpace(t.Subject) ? Defaults(s.Org).Subject : t.Subject, s);

    static string Apply(string tpl, HealthMonitor.Snapshot s) =>
        tpl.Replace("{status}", StatusLabel(s.Overall))
           .Replace("{org}", s.Org)
           .Replace("{time}", s.At.ToString("yyyy-MM-dd HH:mm 'UTC'"));

    /// <summary>Renders the email. <paramref name="logoUrl"/> is an absolute URL (email clients need one);
    /// <paramref name="companyName"/>, when set, is the brand name shown in the header instead of the org.</summary>
    public static string Html(Template t, HealthMonitor.Snapshot s, string? logoUrl = null, string? companyName = null)
    {
        var th = ThemeOf(t.Style);
        var brand = string.IsNullOrWhiteSpace(companyName) ? s.Org : companyName!;
        var accent = SafeColor(t.Accent, "#2563eb");
        var (overallLabel, overallBg, overallFg, overallDot) = Status(s.Overall, th);
        var title = E(string.IsNullOrWhiteSpace(t.Title) ? "System health report" : t.Title);
        var intro = E(t.Intro ?? "");
        var footer = E(t.Footer ?? "");
        var okCount = s.Checks.Count(c => c.Level == HealthMonitor.Level.Ok);
        var issueCount = s.Checks.Count - okCount;

        var rows = new StringBuilder();
        foreach (var c in s.Checks)
        {
            var (_, _, fg, dot) = Status(c.Level, th);
            rows.Append($@"
          <tr>
            <td style=""padding:13px 0 13px 26px;border-bottom:1px solid {th.RowBorder};vertical-align:top;"">
              <span style=""color:{dot};font-size:15px;line-height:1;"">&#9679;</span>
              <span style=""font-weight:600;color:{th.RowLabel};font-size:14px;"">&nbsp;{E(c.Label)}</span>
              {(c.Note != null ? $@"<div style=""margin-left:21px;color:{th.Muted};font-size:12px;line-height:1.4;margin-top:3px;"">{E(c.Note)}</div>" : "")}
            </td>
            <td style=""padding:13px 26px 13px 10px;border-bottom:1px solid {th.RowBorder};text-align:right;white-space:nowrap;vertical-align:top;font-weight:600;font-size:14px;color:{fg};"">{E(c.Value)}</td>
          </tr>");
        }

        var cta = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" : $@"
        <tr><td style=""padding:22px 26px 6px;text-align:center;"">
          <a href=""{E(s.BaseUrl!)}"" style=""display:inline-block;background:{accent};color:#ffffff;text-decoration:none;font-weight:600;font-size:14px;padding:12px 28px;border-radius:9px;"">Open the console</a>
        </td></tr>";

        return Shell(th, accent, brand, title, logoUrl, $"{s.At:yyyy-MM-dd}", $"{s.At:HH:mm} UTC",
            summary: $@"
        <tr><td style=""padding:2px 26px 18px;"">
          <table role=""presentation"" cellpadding=""0"" cellspacing=""0""><tr>
            <td style=""vertical-align:middle;padding-right:14px;"">
              <span style=""display:inline-block;background:{overallBg};color:{overallFg};font-weight:600;font-size:13px;line-height:1;padding:8px 14px;border-radius:999px;white-space:nowrap;""><span style=""color:{overallDot};"">&#9679;</span>&nbsp;{overallLabel}</span>
            </td>
            <td style=""vertical-align:middle;color:{th.Subtle};font-size:13px;line-height:1.45;"">{intro}</td>
          </tr></table>
        </td></tr>",
            kpis: Kpis(th, ("Checks", s.Checks.Count.ToString()), ("Healthy", okCount.ToString()), ("To watch", issueCount.ToString())),
            sectionTitle: "System checks",
            rowsHtml: rows.ToString(),
            cta: cta,
            footer: footer);
    }

    // ---------- Shared professional shell ----------
    static string Shell(Theme th, string accent, string brand, string subtitle, string? logoUrl,
        string dateLine, string timeLine, string summary, string kpis, string sectionTitle, string rowsHtml, string cta, string footer)
    {
        return $@"<!doctype html>
<html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;background:{th.Page};font-family:{Font};color:{th.Title};"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:{th.Page};padding:28px 12px;""><tr><td align=""center"">
  <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;background:{th.Card};border:1px solid {th.CardBorder};border-radius:16px;overflow:hidden;"">
    <tr><td style=""height:4px;background:{accent};font-size:0;line-height:0;"">&nbsp;</td></tr>
    <tr><td style=""padding:22px 26px 16px;"">
      <table role=""presentation"" width=""100%""><tr>
        <td style=""vertical-align:middle;"">
          <table role=""presentation"" cellpadding=""0"" cellspacing=""0""><tr>
            <td style=""vertical-align:middle;padding-right:12px;"">{BrandMark(logoUrl, brand, accent)}</td>
            <td style=""vertical-align:middle;"">
              <div style=""font-size:17px;font-weight:700;color:{th.Title};line-height:1.2;"">{E(brand)}</div>
              <div style=""font-size:12.5px;color:{th.Subtle};margin-top:2px;"">{E(subtitle)}</div>
            </td>
          </tr></table>
        </td>
        <td style=""text-align:right;vertical-align:middle;color:{th.Muted};font-size:12px;white-space:nowrap;line-height:1.4;"">{E(dateLine)}<br>{E(timeLine)}</td>
      </tr></table>
    </td></tr>
    {summary}
    {kpis}
    {(string.IsNullOrEmpty(sectionTitle) ? "" : $@"<tr><td style=""padding:16px 26px 2px;""><div style=""font-size:11px;font-weight:700;letter-spacing:.06em;text-transform:uppercase;color:{th.LabelMuted};"">{E(sectionTitle)}</div></td></tr>")}
    <tr><td style=""padding:0;"">
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border-collapse:collapse;"">{rowsHtml}</table>
    </td></tr>
    {cta}
    <tr><td style=""padding:18px 26px 24px;text-align:center;color:{th.Muted};font-size:11.5px;line-height:1.6;"">{footer}</td></tr>
  </table>
  </td></tr></table>
</body></html>";
    }

    static string Kpis(Theme th, params (string label, string val)[] tiles)
    {
        var cells = new StringBuilder();
        foreach (var (label, val) in tiles)
            cells.Append($@"<td width=""33.33%"" style=""padding:0 6px;vertical-align:top;"">
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:{th.TileBg};border:1px solid {th.TileBorder};border-radius:12px;""><tr><td style=""padding:14px 16px;"">
            <div style=""font-size:10px;font-weight:700;letter-spacing:.06em;text-transform:uppercase;color:{th.LabelMuted};"">{E(label)}</div>
            <div style=""font-size:21px;font-weight:700;color:{th.KpiVal};margin-top:5px;line-height:1.1;"">{val}</div>
          </td></tr></table></td>");
        return $@"<tr><td style=""padding:0 20px 6px;""><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0""><tr>{cells}</tr></table></td></tr>";
    }

    static string BrandMark(string? logoUrl, string brand, string accent)
    {
        if (!string.IsNullOrWhiteSpace(logoUrl))
            return $@"<img src=""{E(logoUrl!)}"" alt="""" width=""40"" style=""display:block;max-height:40px;border:0;outline:none;border-radius:9px;"">";
        var initial = string.IsNullOrWhiteSpace(brand) ? "M" : brand.Trim().Substring(0, 1).ToUpperInvariant();
        return $@"<table role=""presentation"" cellpadding=""0"" cellspacing=""0""><tr><td width=""40"" height=""40"" style=""width:40px;height:40px;background:{accent};border-radius:11px;text-align:center;vertical-align:middle;color:#ffffff;font-size:18px;font-weight:700;"">{E(initial)}</td></tr></table>";
    }

    // Exposed so the other digests (alerts, reports) share the exact same shell + tiles + theme.
    internal static string SharedShell(Theme th, string accent, string brand, string subtitle, string? logoUrl,
        string dateLine, string timeLine, string summary, string kpis, string sectionTitle, string rowsHtml, string cta, string footer)
        => Shell(th, accent, brand, subtitle, logoUrl, dateLine, timeLine, summary, kpis, sectionTitle, rowsHtml, cta, footer);
    internal static string SharedKpis(Theme th, params (string label, string val)[] tiles) => Kpis(th, tiles);
    internal static string Esc(string s) => E(s);
    internal static string SafeAccent(string? c) => SafeColor(c, "#2563eb");

    public static string Text(HealthMonitor.Snapshot s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{s.Org} system health — {StatusLabel(s.Overall)}");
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
