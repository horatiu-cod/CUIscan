using FirmeCheck.Core;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorPages();
builder.Services.AddSingleton(new OnrcRegistrySearchService(
    OnrcDataPaths.Resolve(builder.Configuration["Onrc:DataDirectory"])));
builder.Services.AddSingleton(new AnafRequestThrottle(TimeSpan.FromMilliseconds(1100)));
builder.Services.AddTransient<CompanyVerificationOrchestrator>();
builder.Services.AddSingleton<IBpiLookupService>(builder.Environment.IsDevelopment()
    ? new BpiDemoLookupService()
    : new BpiUnavailableLookupService());
builder.Services.AddHttpClient<AnafLookupService>(client =>
{
    client.BaseAddress = new Uri("https://webservicesp.anaf.ro/");
    client.Timeout = TimeSpan.FromSeconds(20);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("FirmeCheck/1.0");
});
builder.Services.AddHttpClient<AnafFinancialHistoryService>(client =>
{
    client.BaseAddress = new Uri("https://webservicesp.anaf.ro/");
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("FirmeCheck/1.0");
});
builder.Services.AddHttpClient<EcrisLookupService>(client =>
{
    client.BaseAddress = new Uri("http://portalquery.just.ro/");
    client.Timeout = TimeSpan.FromSeconds(45);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("FirmeCheck/1.0");
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseHsts();
app.UseRouting();
app.UseAuthorization();
app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();
