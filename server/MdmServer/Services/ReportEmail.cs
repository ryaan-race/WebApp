using System.Net;
using System.Text;

namespace MdmServer.Services;

/// <summary>Builds the scheduled fleet-summary report using the shared professional email shell:
/// KPI tiles + group / Android-version breakdowns, with a devices CSV attached by the sender.</summary>
public class ReportEmail
{
    public record Snapshot(int Total, int Online, int Offline, int Compliant, int NonCompliant,
        int Rooted, int Lost, int OpenAlerts, List<(string label, int count)> Groups,
        List<(string label, int count)> Android, DateTime At, string Org, string? BaseUrl);

    public static string Html(Snapshot s, string accent, string? logoUrl, string? companyName, HealthEmail.Theme? theme = null)
    {
        var th = theme ?? HealthEmail.Light;
        var brand = string.IsNullOrWhiteSpace(companyName) ? s.Org : companyName!;
        accent = HealthEmail.SafeAccent(accent);
        string E(string x) => HealthEmail.Esc(x);

        string Tile(string label, int val, string color) => $@"<td width=""25%"" style=""padding:0 5px;vertical-align:top;"">
          <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:{th.TileBg};border:1px solid {th.TileBorder};border-radius:12px;""><tr><td style=""padding:13px 6px;text-align:center;"">
            <div style=""font-size:23px;font-weight:800;line-height:1;color:{color};"">{val}</div>
            <div style=""font-size:10px;font-weight:700;letter-spacing:.05em;text-transform:uppercase;color:{th.LabelMuted};margin-top:6px;"">{E(label)}</div>
          </td></tr></table></td>";

        var green = th.OkFg; var muted = th.Muted; var amber = th.WarnFg; var red = th.BadFg;
        var kpis =
            $@"<tr><td style=""padding:4px 20px 2px;""><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0""><tr>{Tile("Devices", s.Total, th.KpiVal)}{Tile("Online", s.Online, green)}{Tile("Not compliant", s.NonCompliant, s.NonCompliant > 0 ? amber : green)}{Tile("Open alerts", s.OpenAlerts, s.OpenAlerts > 0 ? red : green)}</tr></table></td></tr>
            <tr><td style=""padding:0 20px 6px;""><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0""><tr>{Tile("Offline", s.Offline, muted)}{Tile("Compliant", s.Compliant, green)}{Tile("Rooted", s.Rooted, s.Rooted > 0 ? red : green)}{Tile("Lost mode", s.Lost, s.Lost > 0 ? red : muted)}</tr></table></td></tr>";

        string Breakdown(string title, List<(string label, int count)> items)
        {
            if (items.Count == 0) return "";
            var sb = new StringBuilder();
            sb.Append($@"<tr><td style=""padding:16px 26px 2px;""><div style=""font-size:11px;font-weight:700;letter-spacing:.06em;text-transform:uppercase;color:{th.LabelMuted};"">{E(title)}</div></td></tr>");
            foreach (var i in items.Take(8))
                sb.Append($@"<tr><td style=""padding:0 26px;""><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border-bottom:1px solid {th.RowBorder};""><tr>
                  <td style=""padding:11px 0;font-size:13.5px;color:{th.Subtle};"">{E(i.label)}</td>
                  <td style=""padding:11px 0;text-align:right;font-size:13.5px;font-weight:700;color:{th.RowLabel};"">{i.count}</td>
                </tr></table></td></tr>");
            return sb.ToString();
        }

        var rowsHtml = Breakdown("Devices by group", s.Groups) + Breakdown("Android versions", s.Android);

        var cta = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" : $@"
        <tr><td style=""padding:22px 26px 6px;text-align:center;"">
          <a href=""{E(s.BaseUrl!)}"" style=""display:inline-block;background:{accent};color:#ffffff;text-decoration:none;font-weight:600;font-size:14px;padding:12px 28px;border-radius:9px;"">Open the console</a>
        </td></tr>";

        var summary = $@"<tr><td style=""padding:2px 26px 14px;color:{th.Subtle};font-size:13.5px;line-height:1.5;"">Scheduled summary of your device fleet. The full device list is attached as a CSV.</td></tr>";

        return HealthEmail.SharedShell(th, accent, brand, "Fleet report", logoUrl, $"{s.At:yyyy-MM-dd}", $"{s.At:HH:mm} UTC",
            summary: summary, kpis: kpis, sectionTitle: "", rowsHtml: rowsHtml, cta: cta,
            footer: "The full device list is attached as a CSV. Automated fleet report from your MDM console.");
    }

    public static string Text(Snapshot s) =>
        $"{s.Org} fleet report — {s.At:yyyy-MM-dd HH:mm} UTC\n\n" +
        $"Devices: {s.Total}\nOnline: {s.Online}\nOffline: {s.Offline}\nCompliant: {s.Compliant}\n" +
        $"Not compliant: {s.NonCompliant}\nRooted: {s.Rooted}\nLost mode: {s.Lost}\nOpen alerts: {s.OpenAlerts}\n\n" +
        "The full device list is attached as a CSV.";
}
