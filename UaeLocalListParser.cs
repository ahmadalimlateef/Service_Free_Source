using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using ExcelDataReader;
using OFACSdnService.Models;

namespace OFACSdnService;

// ================================================================
// UAE LOCAL TERRORIST LIST (uaeiec.gov.ae Excel file)
// Sheets: Individuals, Organizations, Entities (+ two delisted sheets, skipped)
// ================================================================
public static class UaeLocalListParser
{
    private const int HeaderRows = 3;   // title, section headings, column headings

    static UaeLocalListParser() =>
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

    // Finds the current .xls link on the Local Terrorist List page (the FileID changes on every update)
    public static async Task<string?> FindExcelUrlAsync(HttpClient client, string pageUrl, ILogger logger, CancellationToken ct)
    {
        var html    = await client.GetStringAsync(pageUrl, ct);
        var baseUri = new Uri(pageUrl);
        var fileIds = Regex.Matches(html, @"API/Upload/DownloadFile\?FileID=([0-9a-fA-F-]{36})")
                           .Select(m => m.Groups[1].Value).Distinct();

        foreach (var id in fileIds)
        {
            var url = new Uri(baseUri, $"/API/Upload/DownloadFile?FileID={id}").ToString();
            using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            var name = resp.Content.Headers.ContentDisposition?.FileNameStar
                    ?? resp.Content.Headers.ContentDisposition?.FileName ?? "";
            if (name.Trim('"').EndsWith(".xls", StringComparison.OrdinalIgnoreCase) ||
                name.Trim('"').EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("[UAE LOCAL LIST] Excel file found: {Name}", name.Trim('"'));
                return url;
            }
        }
        return null;
    }

    public static List<UaeLocalEntry> Parse(byte[] excel, ILogger logger)
    {
        using var stream = new MemoryStream(excel);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var ds = reader.AsDataSet();

        var results = new List<UaeLocalEntry>();
        if (ds.Tables.Count < 3)
        {
            logger.LogWarning("[UAE LOCAL LIST] Expected at least 3 sheets, found {Count}", ds.Tables.Count);
            return results;
        }

        results.AddRange(ParseIndividuals(ds.Tables[0], logger));
        results.AddRange(ParseOrganizations(ds.Tables[1], logger));
        results.AddRange(ParseEntities(ds.Tables[2], logger));
        return results;
    }

    // # | Category | Nationality | FamilyAr | FamilyEn | FullAr | FullEn | DOB | POB | Name | Street | City | Country | IdType | IdNo | Issuer | IssueDate | Expiry | Other
    private static IEnumerable<UaeLocalEntry> ParseIndividuals(DataTable t, ILogger logger)
    {
        for (int i = HeaderRows; i < t.Rows.Count; i++)
        {
            var r = t.Rows[i];
            if (!IsDataRow(r)) continue;
            yield return new UaeLocalEntry
            {
                Category          = C(r, 1),
                Nationality       = C(r, 2),
                FamilyNameArabic  = C(r, 3),
                FamilyNameEnglish = C(r, 4),
                FullNameArabic    = C(r, 5),
                FullNameEnglish   = C(r, 6),
                DOB               = D(r, 7),
                PlaceofBirth      = C(r, 8),
                ListedName        = C(r, 9),
                Street            = C(r, 10),
                City              = C(r, 11),
                Country           = C(r, 12),
                IDType            = C(r, 13),
                IDNumber          = C(r, 14),
                PlaceofIssue      = C(r, 15),
                DateofIssue       = D(r, 16),
                ExpiryDate        = D(r, 17),
                OtherInformation  = C(r, 18),
            };
        }
    }

    // # | Category | FullEn | Name (Arabic) | Other
    private static IEnumerable<UaeLocalEntry> ParseOrganizations(DataTable t, ILogger logger)
    {
        for (int i = HeaderRows; i < t.Rows.Count; i++)
        {
            var r = t.Rows[i];
            if (!IsDataRow(r)) continue;
            yield return new UaeLocalEntry
            {
                Category         = C(r, 1),
                FullNameEnglish  = C(r, 2),
                ListedName       = C(r, 3),
                OtherInformation = C(r, 4),
            };
        }
    }

    // # | Category | FullAr | FullEn | Name | License No | License Expiry | HQ | Notes | Other
    private static IEnumerable<UaeLocalEntry> ParseEntities(DataTable t, ILogger logger)
    {
        for (int i = HeaderRows; i < t.Rows.Count; i++)
        {
            var r = t.Rows[i];
            if (!IsDataRow(r)) continue;
            var notes = C(r, 8);
            var other = C(r, 9);
            yield return new UaeLocalEntry
            {
                Category         = C(r, 1),
                FullNameArabic   = C(r, 2),
                FullNameEnglish  = C(r, 3),
                ListedName       = C(r, 4),
                IDType           = C(r, 5).Length > 0 ? "License" : "",
                IDNumber         = C(r, 5),
                ExpiryDate       = D(r, 6),
                Country          = C(r, 7),
                OtherInformation = string.Join(" - ", new[] { notes, other }.Where(v => v.Length > 0)),
            };
        }
    }

    // A data row has a numeric # and at least one name
    private static bool IsDataRow(DataRow r) =>
        int.TryParse(C(r, 0), out _) && r.ItemArray.Skip(1).Any(v => !string.IsNullOrWhiteSpace(v?.ToString()));

    private static string C(DataRow r, int col)
    {
        if (col >= r.Table.Columns.Count) return "";
        var v = Regex.Replace(r[col]?.ToString() ?? "", @"\s+", " ").Trim();
        return v == "-" ? "" : v;
    }

    // Excel dates come as DateTime; keep M/d/yyyy like the existing data
    private static string D(DataRow r, int col)
    {
        if (col < r.Table.Columns.Count && r[col] is DateTime dt)
            return dt.ToString("M/d/yyyy", CultureInfo.InvariantCulture);
        return C(r, col);
    }
}
