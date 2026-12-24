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
        Intro: "Here is the scheduled status of your Prime Shield server and the machine it runs on.",
        Footer: "Automated health digest from Prime Shield. You are receiving this because health emails are enabled in Settings.",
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

    // ---------- Shared building blocks exposed to the other digests ----------
    public record Stat(string Value, string Label);
    public record Badge(string Label, string Dot);
    public record Card(string Label, string Value, string? Sub, string Edge, string ValueColor);

    static (string label, string dot, string fg) Status(HealthMonitor.Level l, Theme t) => l switch
    {
        HealthMonitor.Level.Bad => ("Needs attention", t.BadDot, t.BadFg),
        HealthMonitor.Level.Warn => ("Warning", t.WarnDot, t.WarnFg),
        _ => ("All systems healthy", t.OkDot, t.OkFg),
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

    /// <summary>Renders the health email with the console-style gradient hero + colored-edge cards.</summary>
    public static string Html(Template t, HealthMonitor.Snapshot s, string? logoUrl = null, string? companyName = null)
    {
        var th = ThemeOf(t.Style);
        var brand = string.IsNullOrWhiteSpace(companyName) ? s.Org : companyName!;
        var accent = SafeColor(t.Accent, "#2563eb");
        var (statusLabel, statusDot, _) = Status(s.Overall, th);
        var intro = E(t.Intro ?? "");
        var footer = E(t.Footer ?? "");
        var okCount = s.Checks.Count(c => c.Level == HealthMonitor.Level.Ok);
        var issueCount = s.Checks.Count - okCount;

        var cards = s.Checks.Select(c =>
        {
            var (_, dot, fg) = Status(c.Level, th);
            return new Card(c.Label, c.Value, c.Note, dot, fg);
        }).ToList();

        var body = (string.IsNullOrWhiteSpace(intro) ? "" : $@"<tr><td style=""padding:18px 26px 2px;color:{th.Subtle};font-size:13px;line-height:1.5;"">{intro}</td></tr>")
                 + Cards(th, cards);

        var cta = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" : Cta(accent, s.BaseUrl!, "Open the console");

        return Shell(th, accent, brand, $"System health · {s.At:yyyy-MM-dd HH:mm} UTC", logoUrl,
            new Badge(statusLabel, statusDot),
            new[] { new Stat(s.Checks.Count.ToString(), "Checks"), new Stat(okCount.ToString(), "Healthy"), new Stat(issueCount.ToString(), "To watch") },
            body, cta, footer);
    }

    // ---------- Shared professional shell (gradient hero + body) ----------
    static string Shell(Theme th, string accent, string brand, string subtitle, string? logoUrl,
        Badge? badge, IReadOnlyList<Stat> heroStats, string bodyHtml, string cta, string footer)
    {
        var gTop = Shade(accent, .16); var gBot = Shade(accent, -.12);
        var badgeHtml = badge == null ? "" :
            $@"<span style=""display:inline-block;background:rgba(255,255,255,.16);color:#ffffff;border:1px solid rgba(255,255,255,.4);font-weight:600;font-size:12.5px;line-height:1;padding:7px 14px;border-radius:999px;white-space:nowrap;""><span style=""color:{badge.Dot};"">&#9679;</span>&nbsp;{E(badge.Label)}</span>";

        var statsHtml = "";
        if (heroStats.Count > 0)
        {
            var cells = new StringBuilder();
            for (int i = 0; i < heroStats.Count; i++)
            {
                var br = i < heroStats.Count - 1 ? "border-right:1px solid rgba(255,255,255,.22);" : "";
                cells.Append($@"<td width=""{100 / heroStats.Count}%"" style=""text-align:center;{br}"">
                  <div style=""font-size:25px;font-weight:800;color:#ffffff;line-height:1;"">{E(heroStats[i].Value)}</div>
                  <div style=""font-size:10.5px;font-weight:700;letter-spacing:.07em;text-transform:uppercase;color:rgba(255,255,255,.78);margin-top:6px;"">{E(heroStats[i].Label)}</div>
                </td>");
            }
            statsHtml = $@"<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""margin-top:20px;""><tr>{cells}</tr></table>";
        }

        return $@"<!doctype html>
<html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;background:{th.Page};font-family:{Font};color:{th.Title};"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:{th.Page};padding:28px 12px;""><tr><td align=""center"">
  <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;background:{th.Card};border:1px solid {th.CardBorder};border-radius:16px;overflow:hidden;"">
    <tr><td style=""background:{accent};background-image:linear-gradient(135deg,{gTop} 0%,{gBot} 100%);padding:24px 26px 22px;"">
      <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0""><tr>
        <td style=""vertical-align:middle;"">
          <table role=""presentation"" cellpadding=""0"" cellspacing=""0""><tr>
            <td style=""vertical-align:middle;padding-right:12px;"">{HeroMark(logoUrl, brand)}</td>
            <td style=""vertical-align:middle;"">
              <div style=""font-size:18px;font-weight:700;color:#ffffff;line-height:1.2;"">{E(brand)}</div>
              <div style=""font-size:12.5px;color:rgba(255,255,255,.82);margin-top:3px;"">{E(subtitle)}</div>
            </td>
          </tr></table>
        </td>
        <td style=""text-align:right;vertical-align:top;"">{badgeHtml}</td>
      </tr></table>
      {statsHtml}
    </td></tr>
    {bodyHtml}
    {cta}
    <tr><td style=""padding:16px 26px 24px;text-align:center;color:{th.Muted};font-size:11.5px;line-height:1.6;"">{footer}</td></tr>
  </table>
  </td></tr></table>
</body></html>";
    }

    // 2-up colored-edge cards.
    internal static string Cards(Theme th, IReadOnlyList<Card> cards)
    {
        if (cards.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append(@"<tr><td style=""padding:10px 20px 6px;""><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"">");
        for (int i = 0; i < cards.Count; i += 2)
        {
            sb.Append("<tr>");
            sb.Append(CardCell(th, cards[i]));
            if (i + 1 < cards.Count) sb.Append(CardCell(th, cards[i + 1]));
            else sb.Append(@"<td width=""50%"" style=""padding:6px;""></td>");
            sb.Append("</tr>");
        }
        sb.Append("</table></td></tr>");
        return sb.ToString();
    }

    static string CardCell(Theme th, Card c) =>
        $@"<td width=""50%"" style=""padding:6px;vertical-align:top;"">
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:{th.TileBg};border:1px solid {th.TileBorder};border-left:3px solid {c.Edge};border-radius:10px;""><tr><td style=""padding:12px 14px;"">
            <div style=""font-size:10px;font-weight:700;letter-spacing:.05em;text-transform:uppercase;color:{th.LabelMuted};"">{E(c.Label)}</div>
            <div style=""font-size:16px;font-weight:700;color:{c.ValueColor};margin-top:4px;line-height:1.2;"">{E(c.Value)}</div>
            {(string.IsNullOrWhiteSpace(c.Sub) ? "" : $@"<div style=""font-size:11.5px;color:{th.Muted};margin-top:2px;"">{E(c.Sub!)}</div>")}
          </td></tr></table>
        </td>";

    internal static string Cta(string accent, string url, string label) => $@"
        <tr><td style=""padding:18px 26px 6px;text-align:center;"">
          <a href=""{E(url)}"" style=""display:inline-block;background:{accent};color:#ffffff;text-decoration:none;font-weight:600;font-size:14px;padding:12px 30px;border-radius:9px;"">{E(label)}</a>
        </td></tr>";

    static string HeroMark(string? logoUrl, string brand)
    {
        if (!string.IsNullOrWhiteSpace(logoUrl))
            return $@"<img src=""{E(logoUrl!)}"" alt="""" width=""42"" style=""display:block;max-height:42px;border:0;outline:none;border-radius:10px;background:#ffffff;"">";
        var initial = string.IsNullOrWhiteSpace(brand) ? "M" : brand.Trim().Substring(0, 1).ToUpperInvariant();
        return $@"<table role=""presentation"" cellpadding=""0"" cellspacing=""0""><tr><td width=""42"" height=""42"" style=""width:42px;height:42px;background:rgba(255,255,255,.18);border-radius:11px;text-align:center;vertical-align:middle;color:#ffffff;font-size:19px;font-weight:700;"">{E(initial)}</td></tr></table>";
    }

    // Exposed so the other digests (alerts, reports) share the exact same shell + cards + theme.
    internal static string SharedShell(Theme th, string accent, string brand, string subtitle, string? logoUrl,
        Badge? badge, IReadOnlyList<Stat> heroStats, string bodyHtml, string cta, string footer)
        => Shell(th, accent, brand, subtitle, logoUrl, badge, heroStats, bodyHtml, cta, footer);
    internal static string SharedCards(Theme th, IReadOnlyList<Card> cards) => Cards(th, cards);
    internal static string SharedCta(string accent, string url, string label) => Cta(accent, url, label);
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

    // Lighten (f>0, toward white) or darken (f<0, toward black) a #rrggbb colour.
    static string Shade(string hex, double f)
    {
        hex = SafeColor(hex, "#2563eb");
        int r = Convert.ToInt32(hex.Substring(1, 2), 16);
        int g = Convert.ToInt32(hex.Substring(3, 2), 16);
        int b = Convert.ToInt32(hex.Substring(5, 2), 16);
        int Adj(int c) => f >= 0 ? (int)Math.Round(c + (255 - c) * f) : (int)Math.Round(c * (1 + f));
        r = Math.Clamp(Adj(r), 0, 255); g = Math.Clamp(Adj(g), 0, 255); b = Math.Clamp(Adj(b), 0, 255);
        return $"#{r:x2}{g:x2}{b:x2}";
    }
}
