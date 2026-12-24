using System.Text;

namespace MdmServer.Services;

/// <summary>Builds the scheduled fleet-summary report using the shared professional email shell:
/// gradient hero with headline stats + colored-edge metric cards and group / Android breakdowns,
/// with a devices CSV attached by the sender.</summary>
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

        var attention = s.NonCompliant + s.Rooted + s.Lost + s.OpenAlerts;
        var badge = attention > 0
            ? new HealthEmail.Badge("Needs attention", (s.Rooted > 0 || s.Lost > 0) ? th.BadDot : th.WarnDot)
            : new HealthEmail.Badge("All healthy", th.OkDot);

        var heroStats = new[]
        {
            new HealthEmail.Stat(s.Total.ToString(), "Devices"),
            new HealthEmail.Stat(s.Online.ToString(), "Online"),
            new HealthEmail.Stat(s.Compliant.ToString(), "Compliant"),
        };

        string Edge(int v, string onFlag) => v > 0 ? onFlag : th.OkDot;
        var cards = new List<HealthEmail.Card>
        {
            new("Offline", s.Offline.ToString(), "Not seen recently", s.Offline > 0 ? th.WarnDot : th.OkDot, s.Offline > 0 ? th.WarnFg : th.OkFg),
            new("Not compliant", s.NonCompliant.ToString(), "Outside policy", Edge(s.NonCompliant, th.WarnDot), s.NonCompliant > 0 ? th.WarnFg : th.OkFg),
            new("Open alerts", s.OpenAlerts.ToString(), "Unacknowledged", Edge(s.OpenAlerts, th.BadDot), s.OpenAlerts > 0 ? th.BadFg : th.OkFg),
            new("Rooted", s.Rooted.ToString(), "Integrity risk", Edge(s.Rooted, th.BadDot), s.Rooted > 0 ? th.BadFg : th.OkFg),
            new("Lost mode", s.Lost.ToString(), "Flagged lost", Edge(s.Lost, th.BadDot), s.Lost > 0 ? th.BadFg : th.OkFg),
        };

        string Breakdown(string title, List<(string label, int count)> items)
        {
            if (items.Count == 0) return "";
            var sb = new StringBuilder();
            sb.Append($@"<tr><td style=""padding:16px 26px 2px;""><div style=""font-size:11px;font-weight:700;letter-spacing:.06em;text-transform:uppercase;color:{th.LabelMuted};"">{E(title)}</div></td></tr>");
            sb.Append(@"<tr><td style=""padding:0;""><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"">");
            foreach (var i in items.Take(8))
                sb.Append($@"<tr><td style=""padding:0 26px;""><table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""border-bottom:1px solid {th.RowBorder};""><tr>
                  <td style=""padding:11px 0;font-size:13.5px;color:{th.Subtle};"">{E(i.label)}</td>
                  <td style=""padding:11px 0;text-align:right;font-size:13.5px;font-weight:700;color:{th.RowLabel};"">{i.count}</td>
                </tr></table></td></tr>");
            sb.Append("</table></td></tr>");
            return sb.ToString();
        }

        var body = $@"<tr><td style=""padding:18px 26px 2px;color:{th.Subtle};font-size:13px;line-height:1.5;"">Scheduled summary of your device fleet. The full device list is attached as a CSV.</td></tr>"
                 + HealthEmail.SharedCards(th, cards)
                 + Breakdown("Devices by group", s.Groups)
                 + Breakdown("Android versions", s.Android);

        var cta = string.IsNullOrWhiteSpace(s.BaseUrl) ? "" : HealthEmail.SharedCta(accent, s.BaseUrl!, "Open the console");

        return HealthEmail.SharedShell(th, accent, brand, $"Fleet report · {s.At:yyyy-MM-dd} UTC", logoUrl, badge, heroStats, body, cta,
            "The full device list is attached as a CSV. Automated fleet report from your MDM console.");
    }

    public static string Text(Snapshot s) =>
        $"{s.Org} fleet report — {s.At:yyyy-MM-dd HH:mm} UTC\n\n" +
        $"Devices: {s.Total}\nOnline: {s.Online}\nOffline: {s.Offline}\nCompliant: {s.Compliant}\n" +
        $"Not compliant: {s.NonCompliant}\nRooted: {s.Rooted}\nLost mode: {s.Lost}\nOpen alerts: {s.OpenAlerts}\n\n" +
        "The full device list is attached as a CSV.";
}
