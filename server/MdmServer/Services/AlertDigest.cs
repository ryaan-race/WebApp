using System.Net;
using System.Text;

namespace MdmServer.Services;

/// <summary>Builds the daily alert-digest email: an inline-CSS HTML summary of the open alerts,
/// grouped by severity. Shares the company branding (logo + name) used by the other digests.</summary>
public class AlertDigest
{
    public record Row(string Severity, string Title, string? Details, string? DeviceName, DateTime At);

    public record Snapshot(int Critical, int Warning, int Info, int NewCount, int Total,
        List<Row> Alerts, DateTime At, DateTime? Since, string Org, string? BaseUrl);

    static (string bg, string fg, string label) Sev(string s) => s?.ToLowerInvariant() switch
    {
        "critical" => ("#fdecea", "#c0362c", "Critical"),
        "info" => ("#e8efff", "#2563eb", "Info"),
        _ => ("#fef0e1", "#b54708", "Warning"),
    };

    public static string Html(Snapshot s, string accent, string? logoUrl, string? companyName)
    {
        var brand = string.IsNullOrWhiteSpace(companyName) ? s.Org : companyName!;
        accent = System.Text.RegularExpressions.Regex.IsMatch(accent ?? "", "^#[0-9a-fA-F]{6}$") ? accent! : "#2563eb";
        var logo = string.IsNullOrWhiteSpace(logoUrl) ? "" :
            $@"<img src=""{E(logoUrl!)}"" alt="""" style=""display:block;max-height:40px;margin-bottom:12px;border:0;"">";

        string Tile(string label, int val, string color) =>
            $@"<td width=""33%"" style=""padding:7px;""><table role=""presentation"" width=""100%"" style=""background:#fff;border:1px solid #e7eaef;border-radius:10px;""><tr><td style=""padding:12px 14px;text-align:center;"">
              <div style=""font-size:24px;font-weight:800;color:{color};"">{val}</div>
              <div style=""font-size:11px;text-transform:uppercase;letter-spacing:.04em;color:#8a94a6;font-weight:700;margin-top:3px;"">{E(label)}</div>
            </td></tr></table></td>";

        string AlertRow(Row a)
        {
            var (bg, fg, lbl) = Sev(a.Severity);
            var meta = string.Join(" · ", new[] { a.DeviceName, a.At.ToString("MMM d, HH:mm") + " UTC" }.Where(x => !string.IsNullOrWhiteSpace(x)));
            return $@"<tr><td style=""padding:0 16px;""><table role=""presentation"" width=""100%""><tr>
              <td width=""8"" style=""background:{fg};border-radius:3px;"">&nbsp;</td>
              <td style=""padding:10px 0 10px 12px;border-bottom:1px solid #eef1f4;"">
                <span style=""display:inline-block;background:{bg};color:{fg};font-size:10px;font-weight:700;text-transform:uppercase;letter-spacing:.03em;padding:2px 7px;border-radius:999px;"">{lbl}</span>
                <span style=""font-weight:600;color:#1c2430;margin-left:6px;"">{E(a.Title)}</span>
                {(string.IsNullOrWhiteSpace(a.Details) ? "" : $@"<div style=""font-size:12px;color:#667085;margin-top:3px;"">{E(a.Details!)}</div>")}
                <div style=""font-size:11px;color:#98a2b3;margin-top:3px;"">{E(meta)}</div>
              </td></tr></table></td></tr>";
        }

        var console = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" :
            $@"<tr><td style=""padding:16px 7px;text-align:center;""><a href=""{E(s.BaseUrl!.TrimEnd('/'))}/#/alerts"" style=""display:inline-block;background:{accent};color:#fff;text-decoration:none;font-weight:600;padding:11px 24px;border-radius:8px;"">Review alerts</a></td></tr>";

        var body = s.Total == 0
            ? @"<tr><td style=""padding:28px 20px;text-align:center;color:#19a974;font-weight:600;"">✓ No open alerts. Your fleet is all clear.</td></tr>"
            : $@"<tr><td style=""padding:8px 0 4px;""><div style=""padding:0 16px;font-size:12px;color:#8a94a6;font-weight:700;text-transform:uppercase;letter-spacing:.04em;"">Open alerts{(s.Alerts.Count < s.Total ? $" (showing {s.Alerts.Count} of {s.Total})" : "")}</div></td></tr>"
              + string.Join("", s.Alerts.Select(AlertRow));

        var sinceLine = s.Since.HasValue
            ? $"Daily alert digest · {s.NewCount} new since {s.Since.Value:MMM d, HH:mm} UTC"
            : $"Daily alert digest · {s.At:yyyy-MM-dd} UTC";

        return $@"<!doctype html>
<html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;background:#f0f2f6;font-family:'Segoe UI',system-ui,-apple-system,Roboto,sans-serif;color:#1c2430;"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f0f2f6;padding:24px 12px;""><tr><td align=""center"">
  <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;"">
    <tr><td style=""background:{accent};background:linear-gradient(135deg,{accent},#1e40af);padding:24px;border-radius:14px 14px 0 0;"">
      {logo}
      <div style=""color:#fff;font-size:19px;font-weight:700;"">{E(brand)}</div>
      <div style=""color:rgba(255,255,255,.85);font-size:13px;margin-top:2px;"">{E(sinceLine)}</div>
    </td></tr>
    <tr><td style=""background:#f0f2f6;padding:10px 0 0;"">
      <table role=""presentation"" width=""100%""><tr>{Tile("Critical", s.Critical, s.Critical > 0 ? "#c0362c" : "#667085")}{Tile("Warning", s.Warning, s.Warning > 0 ? "#b54708" : "#667085")}{Tile("Info", s.Info, "#2563eb")}</tr></table>
      <table role=""presentation"" width=""100%"" style=""background:#fff;border:1px solid #e7eaef;border-radius:10px;margin:6px 7px;"">
        {body}
      </table>
      <table role=""presentation"" width=""100%"">{console}</table>
    </td></tr>
    <tr><td style=""padding:14px 20px 22px;color:#98a2b3;font-size:11px;line-height:1.5;text-align:center;"">Automated daily alert digest from your MDM console.</td></tr>
  </table>
  </td></tr></table>
</body></html>";
    }

    public static string Text(Snapshot s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{s.Org} — daily alert digest ({s.At:yyyy-MM-dd HH:mm} UTC)");
        sb.AppendLine();
        sb.AppendLine($"Critical: {s.Critical}   Warning: {s.Warning}   Info: {s.Info}");
        if (s.Since.HasValue) sb.AppendLine($"New since last digest: {s.NewCount}");
        sb.AppendLine();
        if (s.Total == 0) { sb.AppendLine("No open alerts. Your fleet is all clear."); return sb.ToString(); }
        sb.AppendLine($"Open alerts ({s.Alerts.Count} of {s.Total} shown):");
        foreach (var a in s.Alerts)
            sb.AppendLine($"- [{Sev(a.Severity).label}] {a.Title}{(a.DeviceName != null ? " · " + a.DeviceName : "")} · {a.At:MMM d HH:mm} UTC");
        return sb.ToString();
    }

    static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
}
