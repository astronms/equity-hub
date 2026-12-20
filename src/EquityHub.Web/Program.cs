using System.Globalization;
using EquityHub.Application;
using EquityHub.Infrastructure.ExchangeRates;
using EquityHub.Infrastructure.Persistence;
using EquityHub.Web;
using EquityHub.Web.Components;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MudBlazor.Services;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.DefaultThreadCurrentCulture;
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();
var root = builder.Environment.ContentRootPath;
if (File.Exists(Path.Combine(root, "../../equity-hub.sln"))) root = Path.GetFullPath(Path.Combine(root, "../.."));
var database = Path.GetFullPath(Environment.GetEnvironmentVariable("EQUITY_HUB_DB") ?? "equity-hub.db", root);
var connection = new SqliteConnectionStringBuilder { DataSource = database };
builder.Services.AddDbContextFactory<HubContext>(o => o.UseSqlite(connection.ToString()));
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddMudServices();
builder.Services.AddSingleton(new WebSettings(database + ".settings"));
builder.Services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
builder.Services.AddSingleton<IExchangeRateProvider>(sp => new NbpRateProvider(sp.GetRequiredService<HttpClient>(), database + ".rates"));
builder.Services.AddScoped(sp => new Workspace(sp.GetRequiredService<IDbContextFactory<HubContext>>(),
    sp.GetRequiredService<WebSettings>(), sp.GetRequiredService<IExchangeRateProvider>(), sp.GetRequiredService<HttpClient>(),
    sp.GetRequiredService<Microsoft.JSInterop.IJSRuntime>(), database + ".prices"));
var app = builder.Build();
using (var db = app.Services.GetRequiredService<IDbContextFactory<HubContext>>().CreateDbContext()) db.Database.Migrate();
app.Use(async (context, next) =>
{
    if (context.Connection.RemoteIpAddress is not { } address || !System.Net.IPAddress.IsLoopback(address)
        || context.Request.Host.Host is not ("localhost" or "127.0.0.1" or "[::1]")
        || context.Request.Headers.Origin is { Count: > 0 } origin && origin.ToString() != $"{context.Request.Scheme}://{context.Request.Host}")
    {
        context.Response.StatusCode = 403;
        return;
    }
    await next();
});
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
