using System.Net;
using System.Net.Http;

namespace OFACSdnService;

public class Worker(ILogger<Worker> logger, IConfiguration config, IHttpClientFactory httpFactory,
                    IHostApplicationLifetime lifetime) : BackgroundService
{
    // "RunOnce": true = do one pass and exit (for a scheduler such as an Azure triggered WebJob).
    // Exit code 0 when every list succeeded, 1 when any list or the run itself failed.
    private readonly bool _runOnce = bool.TryParse(config["RunOnce"], out var once) && once;

    private readonly List<string> _failed = [];
    private bool _tablesReady;

    private readonly string _connStr       = config.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string missing");
    private readonly TimeSpan _runInterval = TimeSpan.FromHours(double.Parse(config["RunIntervalHours"] ?? "24"));

    // "RunAtTime" (e.g. "00:00, 08:30"): run every day at these local times instead of every RunIntervalHours from start-up
    private readonly TimeSpan[] _runAtTimes = (config["RunAtTime"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(s => TimeSpan.TryParse(s, out var t) ? t : (TimeSpan?)null)
        .OfType<TimeSpan>().Order().ToArray();

    private DateTime NextRunTime()
    {
        var now = DateTime.Now;
        return _runAtTimes.Select(t => DateTime.Today.Add(t))
                          .Concat(_runAtTimes.Select(t => DateTime.Today.AddDays(1).Add(t)))
                          .First(d => d > now);
    }

    private readonly Dictionary<string, Func<string, ILogger, List<Models.SdnFlatEntry>>> _parsers = new()
    {
        ["OFAC"]         = SdnParser.ParseOfac,
        ["CONSOLIDATED"] = SdnParser.ParseConsolidated,
        ["EURO LIST"]    = SdnParser.ParseEuroList,
        ["UNITED NATION"]= SdnParser.ParseUnitedNation,
        ["UK LIST"]      = SdnParser.ParseUkList,
    };

    private void LogSaved(string name, int saved, DatabaseHelper.SaveResult c) =>
        logger.LogInformation("[{Name}] Saved {Count} entries | New: {New} | Updated: {Updated} | Removed: {Removed}",
                              name, saved, c.New, c.Updated, c.Removed);

    // A run that finds no entries is a failure (blocked site, changed page, empty file), never a success.
    // The log row always carries the run's start/end date-time, whatever the status.
    private async Task LogRunAsync(DatabaseHelper db, string name, string url, int downloaded, int saved, DateTime startTime,
                                   DatabaseHelper.SaveResult? changes, string? zeroReason = null)
    {
        if (downloaded > 0)
        {
            await db.SaveLogAsync(name, url, downloaded, saved, "Success", startTime, changes: changes);
            return;
        }
        var reason = zeroReason ?? "No entries found: the site may be blocking requests or its page/file has changed. Old data kept.";
        logger.LogWarning("[{Name}] {Reason}", name, reason);
        await LogFailedAsync(db, name, url, startTime, reason);
    }

    // Every failed list goes to the log with its error message and counts towards the run's exit code
    private async Task LogFailedAsync(DatabaseHelper db, string name, string url, DateTime startTime, string message)
    {
        _failed.Add(name);
        await db.SaveLogAsync(name, url, 0, 0, "Failed", startTime, message);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OFAC SDN Service started. Mode: {Mode}", _runOnce ? "run once"
            : _runAtTimes.Length > 0 ? "daily at " + string.Join(", ", _runAtTimes.Select(t => t.ToString(@"hh\:mm")))
            : $"every {_runInterval.TotalHours}h");

        ServicePointManager.Expect100Continue = true;
        ServicePointManager.SecurityProtocol  = SecurityProtocolType.Tls12;
        ServicePointManager.ServerCertificateValidationCallback = (_, _, _, _) => true;

        if (_runOnce)
        {
            var ok = await RunPassSafeAsync(stoppingToken);
            Environment.ExitCode = ok ? 0 : 1;
            lifetime.StopApplication();
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_runAtTimes.Length > 0)
            {
                var next = NextRunTime();
                logger.LogInformation("Next run at {Next:dd MMM yyyy HH:mm}", next);
                await WaitUntilAsync(next, stoppingToken);
            }

            await RunPassSafeAsync(stoppingToken);

            if (_runAtTimes.Length == 0) await Task.Delay(_runInterval, stoppingToken);
        }
    }

    // Checks the wall clock at least once a minute. One long Task.Delay drifts when the PC sleeps (the timer
    // stops counting), so runs landed at random times; this runs on time, or right after waking if it was missed.
    private static async Task WaitUntilAsync(DateTime when, CancellationToken ct)
    {
        while (DateTime.Now < when)
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp((when - DateTime.Now).TotalSeconds, 1, 60)), ct);
    }

    // One pass over all lists. An error that stops the whole run (database unreachable, crash) is also written
    // to the log as a "SERVICE RUN" row with its message. Returns true only when nothing failed.
    private async Task<bool> RunPassSafeAsync(CancellationToken stoppingToken)
    {
        _failed.Clear();
        var started = DateTime.Now;
        var db = new DatabaseHelper(_connStr);
        try
        {
            if (!_tablesReady) { await db.EnsureTablesAsync(); _tablesReady = true; }
            await RunPassAsync(db, stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Run stopped by an error");
            try { await LogFailedAsync(db, "SERVICE RUN", "", started, ex.Message); }
            catch (Exception logEx)   // LogFailedAsync has already counted it; only the log row is missing
            {
                logger.LogError(logEx, "Could not write the failure to tbl_goBAL_data_Log");
            }
        }

        if (_failed.Count > 0)
            logger.LogError("Run finished with {Count} failure(s): {Lists}", _failed.Count, string.Join(", ", _failed));
        else
            logger.LogInformation("Run finished: all lists succeeded");
        return _failed.Count == 0;
    }

    private async Task RunPassAsync(DatabaseHelper db, CancellationToken stoppingToken)
    {
        {
            var lists = new[]
            {
                ("OFAC",          config["Lists:OfacUrl"]         ?? ""),
                ("CONSOLIDATED",  config["Lists:ConsolidatedUrl"] ?? ""),
                ("EURO LIST",     config["Lists:EuroUrl"]         ?? ""),
                ("UNITED NATION", config["Lists:UnUrl"]           ?? ""),
                ("UK LIST",       config["Lists:UkUrl"]           ?? ""),
            };

            foreach (var (name, url) in lists)
            {
                if (stoppingToken.IsCancellationRequested) break;
                if (string.IsNullOrEmpty(url)) continue;

                var startTime = DateTime.Now;
                try
                {
                    logger.LogInformation("[{Name}] Downloading from {Url}", name, url);
                    var client     = httpFactory.CreateClient("SDN");
                    var xmlContent = await client.GetStringAsync(url, stoppingToken);
                    logger.LogInformation("[{Name}] Downloaded {Bytes} bytes", name, xmlContent.Length);

                    var entries = _parsers[name](xmlContent, logger);
                    logger.LogInformation("[{Name}] Parsed {Count} entries", name, entries.Count);

                    var savedCount = 0;
                    DatabaseHelper.SaveResult? changes = null;
                    if (entries.Count > 0)
                    {
                        changes = await db.SaveEntriesAsync(entries);
                        savedCount = entries.Count;
                        LogSaved(name, savedCount, changes);
                    }

                    await LogRunAsync(db, name, url, entries.Count, savedCount, startTime, changes);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "[{Name}] Error processing list", name);
                    await LogFailedAsync(db, name, url, startTime, ex.Message);
                }
            }

            var varaUrl = config["Lists:VaraUrl"] ?? "";
            if (!stoppingToken.IsCancellationRequested && !string.IsNullOrEmpty(varaUrl))
            {
                var startTime = DateTime.Now;
                try
                {
                    logger.LogInformation("[VARA] Downloading from {Url}", varaUrl);
                    var html    = await httpFactory.CreateClient("SDN").GetStringAsync(varaUrl, stoppingToken);
                    var entries = EnforcementParser.ParseVara(html, logger);
                    logger.LogInformation("[VARA] Parsed {Count} entries", entries.Count);

                    DatabaseHelper.SaveResult? changes = null;
                    if (entries.Count > 0)
                    {
                        changes = await db.SaveEnforcementAsync(entries);
                        LogSaved("VARA", entries.Count, changes);
                    }
                    await LogRunAsync(db, "VARA", varaUrl, entries.Count, entries.Count, startTime, changes);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "[VARA] Error processing list");
                    await LogFailedAsync(db, "VARA", varaUrl, startTime, ex.Message);
                }
            }

            var scaUrl = config["Lists:ScaIscanUrl"] ?? "";
            if (!stoppingToken.IsCancellationRequested && !string.IsNullOrEmpty(scaUrl))
            {
                var startTime = DateTime.Now;
                try
                {
                    logger.LogInformation("[SCA/CMA] Downloading from {Url}", scaUrl);
                    var client  = httpFactory.CreateClient("SDN");
                    var entries = new List<Models.EnforcementEntry>();
                    var scaBlocked = false;
                    for (var page = 1; page <= 50; page++)
                    {
                        using var resp = await client.GetAsync($"{scaUrl}&page={page}", stoppingToken);
                        if (resp.StatusCode == HttpStatusCode.NotFound && page > 1) break; // past last page
                        var html  = await resp.Content.ReadAsStringAsync(stoppingToken);
                        if (html.Contains("Cloudflare", StringComparison.OrdinalIgnoreCase) &&
                            html.Contains("captcha", StringComparison.OrdinalIgnoreCase))
                        {
                            scaBlocked = true;
                            logger.LogWarning("[SCA/CMA] Blocked by Cloudflare (HTTP {Code})", (int)resp.StatusCode);
                            break;
                        }
                        resp.EnsureSuccessStatusCode();
                        var batch = EnforcementParser.ParseIscanPage(html, logger);
                        if (batch.Count == 0 || entries.Any(e => e.Details == batch[0].Details)) break;
                        entries.AddRange(batch);
                    }
                    logger.LogInformation("[SCA/CMA] Parsed {Count} entries", entries.Count);

                    DatabaseHelper.SaveResult? changes = null;
                    if (entries.Count > 0)
                    {
                        changes = await db.SaveEnforcementAsync(entries);
                        LogSaved("SCA/CMA", entries.Count, changes);
                    }
                    await LogRunAsync(db, "SCA/CMA", scaUrl, entries.Count, entries.Count, startTime, changes, scaBlocked
                        ? "Blocked by the site's Cloudflare protection (captcha page); no entries downloaded. Old data kept."
                        : null);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "[SCA/CMA] Error processing list");
                    await LogFailedAsync(db, "SCA/CMA", scaUrl, startTime, ex.Message);
                }
            }

            var uaePageUrl = config["Lists:UaeLocalPageUrl"] ?? "";
            if (!stoppingToken.IsCancellationRequested && !string.IsNullOrEmpty(uaePageUrl))
            {
                var startTime = DateTime.Now;
                var fileUrl   = uaePageUrl;
                try
                {
                    var client = httpFactory.CreateClient("SDN");
                    fileUrl = await UaeLocalListParser.FindExcelUrlAsync(client, uaePageUrl, logger, stoppingToken)
                              ?? throw new InvalidOperationException("Excel file link not found on the Local Terrorist List page");

                    logger.LogInformation("[UAE LOCAL LIST] Downloading from {Url}", fileUrl);
                    var bytes   = await client.GetByteArrayAsync(fileUrl, stoppingToken);
                    var entries = UaeLocalListParser.Parse(bytes, logger);
                    logger.LogInformation("[UAE LOCAL LIST] Parsed {Count} entries", entries.Count);

                    DatabaseHelper.SaveResult? changes = null;
                    if (entries.Count > 0)
                    {
                        changes = await db.SaveUaeLocalListAsync(entries);
                        LogSaved("UAE LOCAL LIST", entries.Count, changes);
                    }
                    await LogRunAsync(db, "UAE LOCAL LIST", fileUrl, entries.Count, entries.Count, startTime, changes);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "[UAE LOCAL LIST] Error processing list");
                    await LogFailedAsync(db, "UAE LOCAL LIST", fileUrl, startTime, ex.Message);
                }
            }
        }
    }
}
