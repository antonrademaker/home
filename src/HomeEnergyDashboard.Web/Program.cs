using System.Text.Json.Serialization;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using HomeEnergyDashboard.Infrastructure.Data;
using HomeEnergyDashboard.Web;
using HomeEnergyDashboard.Web.Components;

var builder = WebApplication.CreateBuilder(args);
var invalidTelemetrySetting = builder.AddDashboardTelemetry();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<EnergyRuntimeConfiguration>();
builder.Services.AddSingleton<EnergyConfigurationStartupCheck>();
builder.Services.AddHostedService(serviceProvider =>
    serviceProvider.GetRequiredService<EnergyConfigurationStartupCheck>());
builder.Services.AddSingleton<SyntheticEnergyDataSource>();
builder.Services.AddSingleton<HomeAssistantEnergyDataSource>();
builder.Services.AddSingleton<IEnergyDataSource, ConfiguredEnergyDataSource>();
builder.Services.AddSingleton<DashboardCache>();
builder.Services.AddSingleton<IDashboardQuery, DashboardQueryService>();
builder.Services.AddHostedService<EnergyPollingService>();
builder.Services.AddSingleton<IHomeAssistantWebSocketConnector, ClientWebSocketConnector>();
builder.Services.AddHttpClient<HomeAssistantEntityClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
});

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (invalidTelemetrySetting is not null)
{
    app.Logger.LogWarning("Telemetry disabled because {TelemetrySetting} is invalid.", invalidTelemetrySetting);
}
else if (app.Services.GetService<OpenTelemetry.Trace.TracerProvider>() is not null)
{
    app.Use(DashboardTelemetry.LogRequestAsync);
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// TLS is terminated at ingress; the app serves HTTP on the cluster network.
app.MapGet("/health/live", () => TypedResults.Ok(new { status = "live" }));
app.MapGet("/health/sources", (IDashboardQuery dashboardQuery) =>
{
    var snapshot = dashboardQuery.GetSnapshot();
    return TypedResults.Ok(new
    {
        prices = snapshot.Prices.Availability,
        solar = snapshot.Solar.Availability,
        grid = snapshot.Grid.Availability,
        vehicle = snapshot.Vehicle.Availability,
        weather = snapshot.Weather.Availability
    });
});
app.MapGet("/api/dashboard", (IDashboardQuery dashboardQuery) =>
    TypedResults.Ok(dashboardQuery.GetSnapshot()));

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

public partial class Program;
