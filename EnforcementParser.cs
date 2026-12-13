using System.Net;
using System.Text.RegularExpressions;
using OFACSdnService.Models;

namespace OFACSdnService;

public static class EnforcementParser
{
    // ================================================================
    // VARA ENFORCEMENT LIST (HTML table on vara.ae/en/enforcement)
    // ================================================================
    public static List<EnforcementEntry> ParseVara(string html, ILogger logger)
    {
        var results = new List<EnforcementEntry>();
        var table = Regex.Match(html, "<table.*?</table>", RegexOptions.Singleline | RegexOptions.IgnoreCase).Value;
        if (string.IsNullOrEmpty(table))
        {
            logger.LogWarning("[VARA] Enforcement table not found");
            return results;
        }

        foreach (Match row in Regex.Matches(table, "<tr.*?</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            try
            {
                var cells = Regex.Matches(row.Value, "<td[^>]*data-label=\"([^\"]+)\"[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                    .ToDictionary(m => m.Groups[1].Value.Trim(), m => CellText(m.Groups[2].Value), StringComparer.OrdinalIgnoreCase);

                var name = cells.GetValueOrDefault("Full Name of Entity", "");
                if (string.IsNullOrWhiteSpace(name)) continue;

                results.Add(new EnforcementEntry
                {
                    Source     = "VARA",
                    EntityName = name,
                    ActionDate = cells.GetValueOrDefault("Date", ""),
                    Category   = cells.GetValueOrDefault("Category", ""),
                    Details    = cells.GetValueOrDefault("Detail", ""),
                    ActionType = cells.GetValueOrDefault("Type of Enforcement Notice", ""),
                });
            }
            catch (Exception ex) { logger.LogError("[VARA] row error: {msg}", ex.Message); }
        }
        return results;
    }

    // ================================================================
    // SCA/CMA WARNINGS via IOSCO I-SCAN (one HTML results page)
    // ================================================================
    public static List<EnforcementEntry> ParseIscanPage(string html, ILogger logger)
    {
        var results = new List<EnforcementEntry>();
        foreach (Match row in Regex.Matches(html, "<tr.*?</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            try
            {
                var cells = Regex.Matches(row.Value, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                    .Select(m => m.Groups[1].Value).ToList();
                if (cells.Count < 5) continue;

                var commercial = Clean(cells[0]);
                var corporate  = Clean(cells[1]);
                var name       = commercial.Length > 0 ? commercial : corporate;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var alertId = Regex.Match(cells.Count > 5 ? cells[5] : "", @"\?id=(\d+)").Groups[1].Value;
                var details = new List<string>();
                if (corporate.Length > 0 && corporate != name) details.Add($"Corporate Name : {corporate}");
                if (Clean(cells[2]) is { Length: > 0 } url)    details.Add($"URL : {url}");
                if (alertId.Length > 0)                        details.Add($"I-SCAN Id : {alertId}");

                results.Add(new EnforcementEntry
                {
                    Source     = "SCA/CMA",
                    EntityName = name,
                    ActionDate = Clean(cells[4]),
                    Category   = "Unlicensed activities",
                    Details    = string.Join(", ", details),
                    ActionType = "Investor Warning",
                });
            }
            catch (Exception ex) { logger.LogError("[SCA/CMA] row error: {msg}", ex.Message); }
        }
        return results;
    }

    // <div> items become comma-separated values
    private static string CellText(string cellHtml)
    {
        var items = Regex.Matches(cellHtml, "<div[^>]*>(.*?)</div>", RegexOptions.Singleline)
            .Select(m => Clean(m.Groups[1].Value)).Where(v => v.Length > 0).ToList();
        return items.Count > 0 ? string.Join(", ", items) : Clean(cellHtml);
    }

    private static string Clean(string s) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(s, "<[^>]+>", " ")), @"\s+", " ").Trim();
}
