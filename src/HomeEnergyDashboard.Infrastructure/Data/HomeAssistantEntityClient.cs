using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HomeEnergyDashboard.Infrastructure.Configuration;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed record HomeAssistantEntityState(
    string State,
    string? UnitOfMeasurement,
    DateTimeOffset? LastUpdatedUtc,
    JsonElement? PriceIntervalsAttribute)
{
    public JsonElement? SolarSnapshotsAttribute { get; init; }
    public string? HvacAction { get; init; }
    public string? FriendlyName { get; init; }
}

public sealed class HomeAssistantEntityClient(
    HttpClient httpClient,
    EnergyRuntimeConfiguration configuration,
    TimeProvider timeProvider,
    IHomeAssistantWebSocketConnector? webSocketConnector = null,
    EnergyTelemetry? telemetry = null)
{
    private static readonly ClientWebSocketConnector DefaultConnector = new();

    public async Task<HomeAssistantEntityState> ReadStateAsync(
        string entityId,
        CancellationToken cancellationToken)
    {
        var root = await ReadJsonAsync(
            HomeAssistantOperation.States, HttpMethod.Get, $"api/states/{Uri.EscapeDataString(entityId)}", null,
            cancellationToken, entityId: entityId, validateResponse: root => { _ = ParseEntityState(root); });
        return ParseEntityState(root);
    }

    public Task<JsonElement> ReadHistoryAsync(
        IReadOnlyList<string> entityIds,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        bool includeInitialState,
        CancellationToken cancellationToken)
    {
        var path = $"api/history/period/{Uri.EscapeDataString(startUtc.ToString("O", CultureInfo.InvariantCulture))}" +
            $"?filter_entity_id={Uri.EscapeDataString(string.Join(',', entityIds))}" +
            $"&end_time={Uri.EscapeDataString(endUtc.ToString("O", CultureInfo.InvariantCulture))}" +
            "&significant_changes_only=0" + (includeInitialState ? "" : "&skip_initial_state");
        return ReadJsonAsync(HomeAssistantOperation.History, HttpMethod.Get, path, null, cancellationToken, JsonValueKind.Array);
    }

    public Task<JsonElement> ReadSolarForecastAsync(string entryId, CancellationToken cancellationToken) =>
        ReadActionAsync("forecast_solar/get_forecast", new { config_entry = entryId, resolution = "hourly" }, cancellationToken);

    public async Task<JsonElement> ReadHourlyWeatherAsync(string entityId, CancellationToken cancellationToken)
    {
        var forecastEvent = await ExecuteWebSocketAsync(HomeAssistantOperation.ForecastSubscribe, new JsonObject
        {
            ["type"] = "weather/subscribe_forecast",
            ["entity_id"] = entityId,
            ["forecast_type"] = "hourly"
        }, waitForEvent: true, cancellationToken);
        var forecast = forecastEvent.ValueKind == JsonValueKind.Object &&
            forecastEvent.TryGetProperty("forecast", out var periods) ? JsonNode.Parse(periods.GetRawText()) : null;

        // Same shape as the weather.get_forecasts action response.
        return JsonSerializer.SerializeToElement(new JsonObject
        {
            [entityId] = new JsonObject { ["forecast"] = forecast }
        });
    }

    public async Task<string?> ReadWeatherMetadataAsync(string entityId, CancellationToken cancellationToken)
    {
        var root = await ReadJsonAsync(
            HomeAssistantOperation.States, HttpMethod.Get, $"api/states/{Uri.EscapeDataString(entityId)}", null,
            cancellationToken, entityId: entityId);
        if (!root.TryGetProperty("attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Object)
        {
            throw new EnergyDataUnavailableException("invalid-weather-metadata");
        }

        return (
            attributes.TryGetProperty("temperature_unit", out var unit) && unit.ValueKind == JsonValueKind.String
                ? unit.GetString() : null);
    }

    public Task<JsonElement> ReadEnergyStatisticsAsync(
        string entityId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken) =>
        ReadEnergyStatisticsAsync([entityId], startUtc, endUtc, cancellationToken);

    public async Task<JsonElement> ReadEnergyStatisticsAsync(
        IReadOnlyList<string> entityIds,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteWebSocketAsync(HomeAssistantOperation.Statistics, new JsonObject
        {
            ["type"] = "recorder/statistics_during_period",
            ["statistic_ids"] = new JsonArray(entityIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["start_time"] = startUtc.ToString("O", CultureInfo.InvariantCulture),
            ["end_time"] = endUtc.ToString("O", CultureInfo.InvariantCulture),
            ["period"] = "hour",
            ["types"] = new JsonArray("change"),
            ["units"] = new JsonObject { ["energy"] = "kWh" }
        }, waitForEvent: false, cancellationToken);

        // Same shape as the recorder.get_statistics action response; the websocket API uses epoch milliseconds.
        var statistics = new JsonObject();
        foreach (var entityId in entityIds)
        {
                if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty(entityId, out var periods))
                {
                    continue;
                }

                if (periods.ValueKind != JsonValueKind.Array)
                {
                    throw new EnergyDataUnavailableException("invalid-solar-statistics");
                }

                var normalized = new JsonArray();
                foreach (var period in periods.EnumerateArray())
                {
                    if (period.ValueKind != JsonValueKind.Object)
                    {
                        throw new EnergyDataUnavailableException("invalid-solar-statistics");
                    }

                    normalized.Add(new JsonObject
                    {
                        ["start"] = NormalizeTimestamp(period, "start"),
                        ["end"] = NormalizeTimestamp(period, "end"),
                        ["change"] = period.TryGetProperty("change", out var change) ? JsonNode.Parse(change.GetRawText()) : null
                    });
                }

                statistics[entityId] = normalized;
        }

        return JsonSerializer.SerializeToElement(new JsonObject { ["statistics"] = statistics });
    }

    private static JsonNode? NormalizeTimestamp(JsonElement period, string property)
    {
        if (!period.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var milliseconds)
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToString("O", CultureInfo.InvariantCulture)
            : JsonNode.Parse(value.GetRawText());
    }

    private Task<JsonElement> ExecuteWebSocketAsync(
        HomeAssistantOperation operation, JsonObject command, bool waitForEvent, CancellationToken cancellationToken)
    {
        var options = configuration.Read();
        if (configuration.ValidateStartup(options) is not null)
        {
            throw new EnergyDataUnavailableException("invalid-runtime-configuration");
        }

        return HomeAssistantWebSocket.ExecuteAsync(
            webSocketConnector ?? DefaultConnector,
            new Uri(options.HomeAssistant.BaseUrl!, UriKind.Absolute),
            options.HomeAssistant.Token!,
            operation,
            command,
            waitForEvent,
            cancellationToken,
            telemetry);
    }

    private async Task<JsonElement> ReadActionAsync(string action, object data, CancellationToken cancellationToken)
    {
        var root = await ReadJsonAsync(
            HomeAssistantOperation.ForecastAction, HttpMethod.Post, $"api/services/{action}?return_response", data,
            cancellationToken);
        if (!root.TryGetProperty("service_response", out var response) ||
            response.ValueKind != JsonValueKind.Object)
        {
            throw new EnergyDataUnavailableException("invalid-home-assistant-action-response");
        }

        return response;
    }

    private Task<JsonElement> ReadJsonAsync(
        HomeAssistantOperation operation, HttpMethod method, string path, object? body, CancellationToken cancellationToken,
        JsonValueKind rootKind = JsonValueKind.Object, string? entityId = null,
        Action<JsonElement>? validateResponse = null)
    {
        var options = configuration.Read();
        var configurationError = configuration.ValidateStartup(options);
        if (configurationError is not null)
        {
            throw new EnergyDataUnavailableException("invalid-runtime-configuration");
        }

        var baseUri = new Uri(options.HomeAssistant.BaseUrl!, UriKind.Absolute);
        var requestUri = new Uri(baseUri, path);
        return telemetry is null
            ? SendAsync()
            : telemetry.ReadUpstreamAsync(operation, requestUri, entityId, SendAsync, cancellationToken);

        async Task<JsonElement> SendAsync()
        {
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
                    if (document.RootElement.ValueKind != rootKind)
                    {
                        throw new EnergyDataUnavailableException("invalid-home-assistant-payload");
                    }

                    validateResponse?.Invoke(document.RootElement);
                    return document.RootElement.Clone();
                }
                catch (JsonException)
                {
                    throw new EnergyDataUnavailableException("invalid-home-assistant-payload");
                }
            }

            throw new EnergyDataUnavailableException("home-assistant-retries-exhausted");
        }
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
        string? hvacAction = null;
        string? friendlyName = null;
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
            if (attributes.TryGetProperty("hvac_action", out var actionElement) &&
                actionElement.ValueKind == JsonValueKind.String)
            {
                hvacAction = actionElement.GetString();
            }
            if (attributes.TryGetProperty("friendly_name", out var nameElement) &&
                nameElement.ValueKind == JsonValueKind.String)
            {
                friendlyName = nameElement.GetString();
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
            SolarSnapshotsAttribute = solarSnapshots,
            HvacAction = hvacAction,
            FriendlyName = friendlyName
        };
    }

    private static bool IsRetryable(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.TooManyRequests || (int)statusCode >= 500;
}
