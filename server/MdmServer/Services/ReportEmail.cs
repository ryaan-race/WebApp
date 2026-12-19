using System.Net;
using System.Text;
using MdmServer.Data;
using Microsoft.EntityFrameworkCore;

namespace MdmServer.Services;

/// <summary>Builds the scheduled fleet-summary report: an inline-CSS HTML email plus a devices CSV
/// attachment. Shares the company branding (logo + name) used by the health digest.</summary>
public class ReportEmail
{
    public record Snapshot(int Total, int Online, int Offline, int Compliant, int NonCompliant,
        int Rooted, int Lost, int OpenAlerts, List<(string label, int count)> Groups,
        List<(string label, int count)> Android, DateTime At, string Org, string? BaseUrl);

    public static string Html(Snapshot s, string accent, string? logoUrl, string? companyName)
    {
        var brand = string.IsNullOrWhiteSpace(companyName) ? s.Org : companyName!;
        accent = System.Text.RegularExpressions.Regex.IsMatch(accent ?? "", "^#[0-9a-fA-F]{6}$") ? accent! : "#2563eb";
        var logo = string.IsNullOrWhiteSpace(logoUrl) ? "" :
            $@"<img src=""{E(logoUrl!)}"" alt="""" style=""display:block;max-height:40px;margin-bottom:12px;border:0;"">";

        string Tile(string label, object val, string color) =>
            $@"<td width=""25%"" style=""padding:7px;""><table role=""presentation"" width=""100%"" style=""background:#fff;border:1px solid #e7eaef;border-radius:10px;""><tr><td style=""padding:12px 14px;text-align:center;"">
              <div style=""font-size:24px;font-weight:800;color:{color};"">{E(val.ToString() ?? "")}</div>
              <div style=""font-size:11px;text-transform:uppercase;letter-spacing:.04em;color:#8a94a6;font-weight:700;margin-top:3px;"">{E(label)}</div>
            </td></tr></table></td>";

        string Breakdown(string title, List<(string label, int count)> items) =>
            items.Count == 0 ? "" : $@"<tr><td style=""padding:6px 7px 0;""><table role=""presentation"" width=""100%"" style=""background:#fff;border:1px solid #e7eaef;border-radius:10px;""><tr><td style=""padding:14px 16px;"">
              <div style=""font-weight:700;color:#1c2430;margin-bottom:8px;"">{E(title)}</div>
              {string.Join("", items.Take(8).Select(i => $@"<div style=""display:flex;justify-content:space-between;font-size:13px;color:#475467;padding:3px 0;""><span>{E(i.label)}</span><span style=""font-weight:600;"">{i.count}</span></div>"))}
            </td></tr></table></td></tr>";

        var console = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" :
            $@"<tr><td style=""padding:16px 7px;text-align:center;""><a href=""{E(s.BaseUrl!)}"" style=""display:inline-block;background:{accent};color:#fff;text-decoration:none;font-weight:600;padding:11px 24px;border-radius:8px;"">Open the console</a></td></tr>";

        return $@"<!doctype html>
<html><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""></head>
<body style=""margin:0;background:#f0f2f6;font-family:'Segoe UI',system-ui,-apple-system,Roboto,sans-serif;color:#1c2430;"">
  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f0f2f6;padding:24px 12px;""><tr><td align=""center"">
  <table role=""presentation"" width=""600"" cellpadding=""0"" cellspacing=""0"" style=""max-width:600px;width:100%;"">
    <tr><td style=""background:{accent};background:linear-gradient(135deg,{accent},#1e40af);padding:24px;border-radius:14px 14px 0 0;"">
      {logo}
      <div style=""color:#fff;font-size:19px;font-weight:700;"">{E(brand)}</div>
      <div style=""color:rgba(255,255,255,.8);font-size:13px;margin-top:2px;"">Fleet report · {s.At:yyyy-MM-dd HH:mm} UTC</div>
    </td></tr>
    <tr><td style=""background:#f0f2f6;padding:10px 0 0;"">
      <table role=""presentation"" width=""100%""><tr>{Tile("Devices", s.Total, "#1c2430")}{Tile("Online", s.Online, "#19a974")}{Tile("Not compliant", s.NonCompliant, s.NonCompliant > 0 ? "#e8912d" : "#19a974")}{Tile("Open alerts", s.OpenAlerts, s.OpenAlerts > 0 ? "#c0362c" : "#19a974")}</tr></table>
      <table role=""presentation"" width=""100%""><tr>{Tile("Offline", s.Offline, "#667085")}{Tile("Compliant", s.Compliant, "#19a974")}{Tile("Rooted", s.Rooted, s.Rooted > 0 ? "#c0362c" : "#19a974")}{Tile("Lost mode", s.Lost, s.Lost > 0 ? "#c0362c" : "#667085")}</tr></table>
      <table role=""presentation"" width=""100%"" style=""margin-top:4px;"">
        {Breakdown("Devices by group", s.Groups)}
        {Breakdown("Android versions", s.Android)}
        {console}
      </table>
    </td></tr>
    <tr><td style=""padding:14px 20px 22px;color:#98a2b3;font-size:11px;line-height:1.5;text-align:center;"">The full device list is attached as a CSV. Automated fleet report from your MDM console.</td></tr>
  </table>
  </td></tr></table>
</body></html>";
    }

    public static string Text(Snapshot s) =>
        $"{s.Org} fleet report — {s.At:yyyy-MM-dd HH:mm} UTC\n\n" +
        $"Devices: {s.Total}\nOnline: {s.Online}\nOffline: {s.Offline}\nCompliant: {s.Compliant}\n" +
        $"Not compliant: {s.NonCompliant}\nRooted: {s.Rooted}\nLost mode: {s.Lost}\nOpen alerts: {s.OpenAlerts}\n\n" +
        "The full device list is attached as a CSV.";

    static string E(string s) => WebUtility.HtmlEncode(s);
}
