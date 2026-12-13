using OFACSdnService;

var builder = Host.CreateApplicationBuilder(args);

// Secrets (connection string) live in appsettings.Local.json next to the exe; that file is never committed
builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json"), optional: true, reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables();

builder.Services.AddWindowsService(options => options.ServiceName = "OFAC SDN Sync");
builder.Services.AddHttpClient("SDN", client =>
{
    client.Timeout = TimeSpan.FromMinutes(10);
    client.DefaultRequestHeaders.Add("User-Agent",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
    client.DefaultRequestHeaders.Add("Accept", "application/xml, text/xml, */*");
}).ConfigurePrimaryHttpMessageHandler(() =>
    new HttpClientHandler { AllowAutoRedirect = true });

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
