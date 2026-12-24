using System.Text;

namespace MdmServer.Services;

/// <summary>Builds the daily alert-digest email using the shared professional email shell:
/// severity KPI tiles + a clean list of open alerts. Shares company branding (logo + name).</summary>
public class AlertDigest
{
    public record Row(string Severity, string Title, string? Details, string? DeviceName, DateTime At);

    public record Snapshot(int Critical, int Warning, int Info, int NewCount, int Total,
        List<Row> Alerts, DateTime At, DateTime? Since, string Org, string? BaseUrl);

    static (string bg, string fg, string bar, string label) Sev(string s, HealthEmail.Theme t) => s?.ToLowerInvariant() switch
    {
        "critical" => (t.BadBg, t.BadFg, t.BadDot, "Critical"),
        "info" => (t.InfoBg, t.InfoFg, t.InfoDot, "Info"),
        _ => (t.WarnBg, t.WarnFg, t.WarnDot, "Warning"),
    };

    public static string Html(Snapshot s, string accent, string? logoUrl, string? companyName, HealthEmail.Theme? theme = null)
    {
        var th = theme ?? HealthEmail.Light;
        var brand = string.IsNullOrWhiteSpace(companyName) ? s.Org : companyName!;
        accent = HealthEmail.SafeAccent(accent);
        string E(string x) => HealthEmail.Esc(x);

        // Colored severity KPI tiles.
        string Tile(string label, int val, string color) => $@"<td width=""33.33%"" style=""padding:0 6px;vertical-align:top;"">
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:{th.TileBg};border:1px solid {th.TileBorder};border-radius:12px;""><tr><td style=""padding:14px 8px;text-align:center;"">
            <div style=""font-size:26px;font-weight:800;line-height:1;color:{(val > 0 ? color : th.Muted)};"">{val}</div>
            <div style=""font-size:10.5px;font-weight:700;letter-spacing:.06em;text-transform:uppercase;color:{th.LabelMuted};margin-top:6px;"">{E(label)}</div>
          </td></tr></table></td>";
        var kpis = $@"<tr><td style=""padding:4px 20px 8px;""><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0""><tr>{Tile("Critical", s.Critical, th.BadFg)}{Tile("Warning", s.Warning, th.WarnFg)}{Tile("Info", s.Info, th.InfoFg)}</tr></table></td></tr>";

        string rowsHtml; string sectionTitle;
        if (s.Total == 0)
        {
            sectionTitle = "";
            rowsHtml = $@"<tr><td style=""padding:28px 26px;text-align:center;color:{th.OkFg};font-weight:600;font-size:14px;"">&#10003;&nbsp; No open alerts. Your fleet is all clear.</td></tr>";
        }
        else
        {
            sectionTitle = s.Alerts.Count < s.Total ? $"Open alerts (showing {s.Alerts.Count} of {s.Total})" : $"Open alerts ({s.Total})";
            var sb = new StringBuilder();
            foreach (var a in s.Alerts)
            {
                var (bg, fg, bar, lbl) = Sev(a.Severity, th);
                var meta = string.Join(" · ", new[] { a.DeviceName, a.At.ToString("MMM d, HH:mm") + " UTC" }.Where(x => !string.IsNullOrWhiteSpace(x)));
                sb.Append($@"
          <tr><td style=""padding:0 26px;"">
            <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border-bottom:1px solid {th.RowBorder};""><tr>
              <td width=""4"" style=""background:{bar};border-radius:3px;font-size:0;line-height:0;"">&nbsp;</td>
              <td style=""padding:12px 0 13px 13px;vertical-align:top;"">
                <span style=""display:inline-block;background:{bg};color:{fg};font-size:10.5px;font-weight:700;letter-spacing:.03em;text-transform:uppercase;line-height:1;padding:4px 9px;border-radius:999px;"">{lbl}</span>
                <span style=""font-weight:600;color:{th.RowLabel};font-size:14px;"">&nbsp;{E(a.Title)}</span>
                {(string.IsNullOrWhiteSpace(a.Details) ? "" : $@"<div style=""font-size:12.5px;color:{th.Subtle};margin-top:5px;line-height:1.45;"">{E(a.Details!)}</div>")}
                {(string.IsNullOrWhiteSpace(meta) ? "" : $@"<div style=""font-size:11.5px;color:{th.Muted};margin-top:5px;"">{E(meta)}</div>")}
              </td>
            </tr></table>
          </td></tr>");
            }
            rowsHtml = sb.ToString();
        }

        var cta = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" : $@"
        <tr><td style=""padding:22px 26px 6px;text-align:center;"">
          <a href=""{E(s.BaseUrl!.TrimEnd('/'))}/#/alerts"" style=""display:inline-block;background:{accent};color:#ffffff;text-decoration:none;font-weight:600;font-size:14px;padding:12px 28px;border-radius:9px;"">Review alerts</a>
        </td></tr>";

        var subtitle = s.Since.HasValue
            ? $"Daily alert digest · {s.NewCount} new since {s.Since.Value:MMM d, HH:mm} UTC"
            : $"Daily alert digest · {s.At:yyyy-MM-dd} UTC";

        return HealthEmail.SharedShell(th, accent, brand, subtitle, logoUrl, $"{s.At:yyyy-MM-dd}", $"{s.At:HH:mm} UTC",
            summary: "", kpis: kpis, sectionTitle: sectionTitle, rowsHtml: rowsHtml, cta: cta,
            footer: "Automated daily alert digest from your MDM console.");
    }

    public static string Text(Snapshot s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{s.Org} — daily alert digest ({s.At:yyyy-MM-dd HH:mm} UTC)");
        sb.AppendLine();
        sb.AppendLine($"Critical: {s.Critical}   Warning: {s.Warning}   Info: {s.Info}");
        if (s.Since.HasValue) sb.AppendLine($"New since last digest: {s.NewCount}");
        sb.AppendLine();
        if (s.Total == 0) sb.AppendLine("No open alerts. Your fleet is all clear.");
        else foreach (var a in s.Alerts)
            sb.AppendLine($"- [{a.Severity}] {a.Title}{(a.DeviceName != null ? $" — {a.DeviceName}" : "")} ({a.At:MMM d, HH:mm} UTC)");
        if (!string.IsNullOrWhiteSpace(s.BaseUrl)) { sb.AppendLine(); sb.AppendLine($"{s.BaseUrl!.TrimEnd('/')}/#/alerts"); }
        return sb.ToString();
    }
}
