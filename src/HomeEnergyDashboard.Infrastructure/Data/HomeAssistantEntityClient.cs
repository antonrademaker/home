using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HomeEnergyDashboard.Infrastructure.Configuration;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed record HomeAssistantEntityState(
    string State,
    string? UnitOfMeasurement,
    DateTimeOffset? LastUpdatedUtc,
    JsonElement? PriceIntervalsAttribute)
{
    public JsonElement? SolarSnapshotsAttribute { get; init; }
}

public sealed class HomeAssistantEntityClient(
    HttpClient httpClient,
    EnergyRuntimeConfiguration configuration,
    TimeProvider timeProvider)
{
    public async Task<HomeAssistantEntityState> ReadStateAsync(
        string entityId,
        CancellationToken cancellationToken)
    {
        var root = await ReadJsonAsync(
            HttpMethod.Get, $"api/states/{Uri.EscapeDataString(entityId)}", null, cancellationToken);
        return ParseEntityState(root);
    }

    public Task<JsonElement> ReadSolarForecastAsync(string entryId, CancellationToken cancellationToken) =>
        ReadActionAsync("forecast_solar/get_forecast", new { config_entry = entryId, resolution = "hourly" }, cancellationToken);

    public Task<JsonElement> ReadHourlyWeatherAsync(string entityId, CancellationToken cancellationToken) =>
        ReadActionAsync("weather/get_forecasts", new { entity_id = entityId, type = "hourly" }, cancellationToken);

    public async Task<(string? TemperatureUnit, string? Attribution)> ReadWeatherMetadataAsync(
        string entityId, CancellationToken cancellationToken)
    {
        var root = await ReadJsonAsync(
            HttpMethod.Get, $"api/states/{Uri.EscapeDataString(entityId)}", null, cancellationToken);
        if (!root.TryGetProperty("attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Object)
        {
            throw new EnergyDataUnavailableException("invalid-weather-metadata");
        }

        return (
            attributes.TryGetProperty("temperature_unit", out var unit) && unit.ValueKind == JsonValueKind.String
                ? unit.GetString() : null,
            attributes.TryGetProperty("attribution", out var attribution) && attribution.ValueKind == JsonValueKind.String
                ? attribution.GetString() : null);
    }

    public Task<JsonElement> ReadEnergyStatisticsAsync(
        string entityId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken) =>
        ReadActionAsync("recorder/get_statistics", new
        {
            statistic_ids = new[] { entityId },
            start_time = startUtc.ToString("O", CultureInfo.InvariantCulture),
            end_time = endUtc.ToString("O", CultureInfo.InvariantCulture),
            period = "hour",
            types = new[] { "change" },
            units = new { energy = "kWh" }
        }, cancellationToken);

    private async Task<JsonElement> ReadActionAsync(string action, object data, CancellationToken cancellationToken)
    {
        var root = await ReadJsonAsync(
            HttpMethod.Post, $"api/services/{action}?return_response", data, cancellationToken);
        if (!root.TryGetProperty("service_response", out var response) ||
            response.ValueKind != JsonValueKind.Object)
        {
            throw new EnergyDataUnavailableException("invalid-home-assistant-action-response");
        }

        return response;
    }

    private async Task<JsonElement> ReadJsonAsync(
        HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var options = configuration.Read();
        var configurationError = configuration.ValidateStartup(options);
        if (configurationError is not null)
        {
            throw new EnergyDataUnavailableException("invalid-runtime-configuration");
        }

        var baseUri = new Uri(options.HomeAssistant.BaseUrl!, UriKind.Absolute);
        var requestUri = new Uri(baseUri, path);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var request = new HttpRequestMessage(method, requestUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.HomeAssistant.Token);
            if (body is not null)
            {
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            }

            using var response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (IsRetryable(response.StatusCode) && attempt < 2)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150 * (attempt + 1)), timeProvider, cancellationToken);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new EnergyDataUnavailableException($"home-assistant-http-{(int)response.StatusCode}");
            }

            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new EnergyDataUnavailableException("invalid-home-assistant-payload");
                }

                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new EnergyDataUnavailableException("invalid-home-assistant-payload");
            }
        }

        throw new EnergyDataUnavailableException("home-assistant-retries-exhausted");
    }

    private static HomeAssistantEntityState ParseEntityState(JsonElement root)
    {
        if (!root.TryGetProperty("state", out var stateElement) ||
            stateElement.ValueKind != JsonValueKind.String)
        {
            throw new EnergyDataUnavailableException("invalid-home-assistant-payload");
        }

        string? unit = null;
        JsonElement? priceIntervals = null;
        JsonElement? solarSnapshots = null;
        if (root.TryGetProperty("attributes", out var attributes) &&
            attributes.ValueKind == JsonValueKind.Object)
        {
            if (attributes.TryGetProperty("unit_of_measurement", out var unitElement) &&
                unitElement.ValueKind == JsonValueKind.String)
            {
                unit = unitElement.GetString();
            }

            if (attributes.TryGetProperty("prices", out var pricesElement))
            {
                priceIntervals = pricesElement.Clone();
            }
            if (attributes.TryGetProperty("snapshots", out var snapshotsElement))
            {
                solarSnapshots = snapshotsElement.Clone();
            }
        }

        DateTimeOffset? lastUpdated = null;
        if (root.TryGetProperty("last_updated", out var updatedElement) &&
            updatedElement.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(
                updatedElement.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var parsedTimestamp))
        {
            lastUpdated = parsedTimestamp.ToUniversalTime();
        }

        return new HomeAssistantEntityState(stateElement.GetString()!, unit, lastUpdated, priceIntervals)
        {
            SolarSnapshotsAttribute = solarSnapshots
        };
    }

    private static bool IsRetryable(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.TooManyRequests || (int)statusCode >= 500;
}
