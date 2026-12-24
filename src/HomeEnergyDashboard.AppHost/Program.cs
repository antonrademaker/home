using Microsoft.Extensions.Configuration;

const string baseUrlKey = "Energy:HomeAssistant:BaseUrl";
const string tokenKey = "Energy:HomeAssistant:Token";

var builder = DistributedApplication.CreateBuilder(args);
var useHomeAssistant = builder.Configuration.GetValue<bool>("Local:UseHomeAssistant");

var dashboard = builder.AddDotnetProject("dashboard",
        Path.Combine("..", "HomeEnergyDashboard.Web", "HomeEnergyDashboard.Web.csproj"),
        options => options.ExcludeLaunchProfile = true)
    .WithHttpEndpoint()
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health/live")
    // The excluded launch profile would otherwise leave the app in Production, where
    // unpublished static web assets (CSS) are not served.
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Energy__Mode", useHomeAssistant ? "HomeAssistant" : "Synthetic");

if (useHomeAssistant)
{
    var secretsPath = builder.UserSecretsManager.FilePath
        ?? throw new InvalidOperationException("AppHost user secrets are not configured.");
    var secrets = new ConfigurationBuilder().AddJsonFile(secretsPath, optional: true).Build();
    var baseUrl = builder.AddParameter("home-assistant-url", RequireSecret(secrets, baseUrlKey), secret: true);
    var token = builder.AddParameter("home-assistant-token", RequireSecret(secrets, tokenKey), secret: true);
    dashboard.WithEnvironment("Energy__HomeAssistant__BaseUrl", baseUrl)
        .WithEnvironment("Energy__HomeAssistant__Token", token);

    foreach (var (key, value) in secrets.GetSection("Energy").AsEnumerable())
    {
        if (value is not null && !key.Equals("Energy:Mode", StringComparison.OrdinalIgnoreCase)
            && !key.Equals(baseUrlKey, StringComparison.OrdinalIgnoreCase)
            && !key.Equals(tokenKey, StringComparison.OrdinalIgnoreCase))
        {
            dashboard.WithEnvironment(key.Replace(":", "__", StringComparison.Ordinal), value);
        }
    }
}

builder.Build().Run();

static string RequireSecret(IConfiguration secrets, string key) =>
    secrets[key] is { } value && !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new InvalidOperationException($"Set the AppHost user secret '{key}' before opting into Home Assistant.");
