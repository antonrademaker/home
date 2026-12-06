using System.Globalization;
using System.Text.Json;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed partial class HomeAssistantEnergyDataSource
{
    private SolarAreaData? _solarDetails;
    private DateTimeOffset _solarDetailsExpireUtc;
    private string? _solarConfiguration;

    private async Task<SolarAreaData> ReadSolarAreaAsync(
        EnergyRuntimeOptions options, CancellationToken cancellationToken)
    {
        var production = await ReadMeasurementAsync(
            options, EnergyRole.SolarProductionPower, MeasurementUnit.Watt, cancellationToken);
        var history = await ReadPowerHistoryPartAsync(
            options, EnergyArea.Solar, [EnergyRole.SolarProductionPower], cancellationToken);
        var now = timeProvider.GetUtcNow();
        var solarConfiguration = JsonSerializer.Serialize(new
        {
            options.Solar, options.Presentation.TimeZone, options.EntityMappings
        });
        if (_solarDetails is not null && now < _solarDetailsExpireUtc && _solarConfiguration == solarConfiguration)
        {
            return WithPowerHistory(_solarDetails with { ProductionPower = production }, history);
        }

        var issues = new List<string>();
        var forecasts = await ReadSolarPartAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(options.Solar.ForecastEntryId))
            {
                throw new EnergyDataUnavailableException("solar-forecast-entry-missing");
            }

            var response = await entityClient.ReadSolarForecastAsync(options.Solar.ForecastEntryId, cancellationToken);
            if (!response.TryGetProperty("wh_period", out var periods) || periods.ValueKind != JsonValueKind.Object)
            {
                throw new EnergyDataUnavailableException("invalid-solar-forecast");
            }

            var hours = new List<Forecast>();
            foreach (var period in periods.EnumerateObject())
            {
                if (!TryParseSolarTimestamp(period.Name, out var start) || period.Value.ValueKind != JsonValueKind.Number ||
                    !period.Value.TryGetDecimal(out var wh) || wh < 0)
                {
                    throw new EnergyDataUnavailableException("invalid-solar-forecast");
                }

                hours.Add(CreateSolarForecast(start, wh / 1000m, now));
            }

            if (hours.Count == 0)
            {
                throw new EnergyDataUnavailableException("solar-forecast-empty");
            }

            return hours.OrderBy(hour => hour.PeriodStartUtc).ToArray();
        }, "SolarForecastIssue", issues, cancellationToken);

        var remaining = await ReadSolarPartAsync(
            () => ReadSolarSummaryAsync(options, EnergyRole.SolarForecastRemainingToday, cancellationToken),
            "SolarForecastIssue", issues, cancellationToken);
        var tomorrow = await ReadSolarPartAsync(
            () => ReadSolarSummaryAsync(options, EnergyRole.SolarForecastTomorrow, cancellationToken),
            "SolarForecastIssue", issues, cancellationToken);
        var weatherAttributionSettings = options.Solar.WeatherAttribution;
        var weatherAttribution = configuration.GetForecastAttribution(weatherAttributionSettings);
        var invalidWeatherAttribution = weatherAttribution is null &&
            (!string.IsNullOrWhiteSpace(weatherAttributionSettings.Name) ||
             !string.IsNullOrWhiteSpace(weatherAttributionSettings.Url) ||
             !string.IsNullOrWhiteSpace(weatherAttributionSettings.LicenseUrl));
        var weather = await ReadSolarPartAsync(async () =>
        {
            if (invalidWeatherAttribution)
            {
                throw new EnergyDataUnavailableException("invalid-weather-attribution");
            }

            var id = RequiredSolarEntity(options, EnergyRole.WeatherForecast);
            var response = await entityClient.ReadHourlyWeatherAsync(id, cancellationToken);
            if (!response.TryGetProperty(id, out var entity) || entity.ValueKind != JsonValueKind.Object ||
                !entity.TryGetProperty("forecast", out var periods) || periods.ValueKind != JsonValueKind.Array)
            {
                throw new EnergyDataUnavailableException("invalid-weather-forecast");
            }

            var hours = new List<SolarWeatherHour>();
            foreach (var period in periods.EnumerateArray())
            {
                if (period.ValueKind != JsonValueKind.Object || !period.TryGetProperty("datetime", out var timestamp) ||
                    !TryParseExplicitOffset(timestamp, out var start))
                {
                    throw new EnergyDataUnavailableException("invalid-weather-forecast");
                }

                var temperature = OptionalNumber(period, "temperature");
                hours.Add(new SolarWeatherHour(
                    start, temperature,
                    period.TryGetProperty("condition", out var condition) && condition.ValueKind == JsonValueKind.String
                        ? condition.GetString() : null,
                    OptionalNumber(period, "cloud_coverage")));
            }

            var temperatureUnit = await entityClient.ReadWeatherMetadataAsync(id, cancellationToken);
            if (temperatureUnit is not ("°C" or "°F"))
            {
                throw new EnergyDataUnavailableException("unsupported-weather-temperature-unit");
            }

            return new SolarWeatherData(hours.Select(hour => temperatureUnit == "°F" &&
                hour.TemperatureCelsius is { } fahrenheit
                ? hour with { TemperatureCelsius = (fahrenheit - 32m) * 5m / 9m }
                : hour).ToArray());
        }, invalidWeatherAttribution ? "SolarWeatherAttributionIssue" : "SolarWeatherIssue", issues, cancellationToken);
        ForecastAttribution? cloudAttribution = null;
        if (weather is not null && weather.Hours.Any(hour => hour.CloudCoveragePercent is null) &&
            configuration.TryGetEntityId(options, EnergyRole.WeatherCloudForecast, out var cloudForecastId))
        {
            var attribution = configuration.GetForecastAttribution(options.Solar.CloudAttribution);
            if (attribution is null)
            {
                issues.Add("SolarCloudAttributionIssue");
                logger?.LogWarning("Hourly cloud forecast skipped because its attribution configuration is invalid.");
            }
            else
            {
                var cloudHours = await ReadSolarPartAsync(
                    () => ReadHourlyCloudCoverageAsync(cloudForecastId, cancellationToken),
                    "SolarCloudForecastIssue", issues, cancellationToken);
                if (cloudHours is not null)
                {
                    var cloudCoverage = cloudHours.ToDictionary(hour => hour.StartUtc, hour => hour.CloudCoveragePercent);
                    var usedCloudCoverage = false;
                    weather = weather with
                    {
                        Hours = weather.Hours.Select(hour =>
                        {
                            if (hour.CloudCoveragePercent is not null ||
                                !cloudCoverage.TryGetValue(hour.StartUtc, out var cloud) || cloud is null)
                            {
                                return hour;
                            }

                            usedCloudCoverage = true;
                            return hour with { CloudCoveragePercent = cloud };
                        }).ToArray()
                    };
                    cloudAttribution = usedCloudCoverage ? attribution : null;
                }
            }
        }

        TimeZoneInfo timeZone;
        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.Presentation.TimeZone);
        }
        catch (TimeZoneNotFoundException)
        {
            throw new EnergyDataUnavailableException("invalid-solar-time-zone");
        }
        catch (InvalidTimeZoneException)
        {
            throw new EnergyDataUnavailableException("invalid-solar-time-zone");
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, timeZone).DateTime);
        var actual = await ReadSolarPartAsync(async () =>
        {
            var id = RequiredSolarEntity(options, EnergyRole.SolarProductionEnergy);
            var response = await entityClient.ReadEnergyStatisticsAsync(
                id, SolarComparisonBuilder.LocalMidnight(today.AddDays(-options.Solar.HistoryDays), timeZone),
                now, cancellationToken);
            if (!response.TryGetProperty("statistics", out var statistics) || statistics.ValueKind != JsonValueKind.Object ||
                !statistics.TryGetProperty(id, out var periods) || periods.ValueKind != JsonValueKind.Array)
            {
                throw new EnergyDataUnavailableException("solar-statistics-unavailable");
            }

            var hours = new List<SolarEnergyHour>();
            foreach (var period in periods.EnumerateArray())
            {
                if (period.ValueKind != JsonValueKind.Object || !period.TryGetProperty("start", out var startElement) ||
                    !TryParseExplicitOffset(startElement, out var start) ||
                    !period.TryGetProperty("end", out var endElement) ||
                    !TryParseExplicitOffset(endElement, out var end) || end != start.AddHours(1))
                {
                    throw new EnergyDataUnavailableException("invalid-solar-statistics");
                }

                if (OptionalNumber(period, "change") is { } change)
                {
                    if (change < 0)
                    {
                        throw new EnergyDataUnavailableException("invalid-solar-statistics");
                    }

                    if (end <= now)
                    {
                        hours.Add(new SolarEnergyHour(start, end, change));
                    }
                }
            }

            if (hours.Select(hour => hour.StartUtc).Distinct().Count() != hours.Count)
            {
                throw new EnergyDataUnavailableException("duplicate-solar-statistics");
            }

            return hours.ToArray();
        }, "SolarActualIssue", issues, cancellationToken);

        var baselines = await ReadSolarPartAsync(async () =>
        {
            var id = RequiredSolarEntity(options, EnergyRole.SolarForecastSnapshots);
            var state = await entityClient.ReadStateAsync(id, cancellationToken);
            if (state.SolarSnapshotsAttribute is not { ValueKind: JsonValueKind.Array } archive)
            {
                throw new EnergyDataUnavailableException("solar-baselines-unavailable");
            }

            var snapshots = new List<SolarForecastSnapshot>();
            foreach (var item in archive.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("date", out var dateElement) ||
                    dateElement.ValueKind != JsonValueKind.String ||
                    !DateOnly.TryParseExact(dateElement.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date) ||
                    !item.TryGetProperty("captured_at", out var captureElement) ||
                    !TryParseExplicitOffset(captureElement, out var capture) ||
                    !item.TryGetProperty("start_utc", out var startElement) ||
                    !TryParseExplicitOffset(startElement, out var start) ||
                    !item.TryGetProperty("wh", out var wh) || wh.ValueKind != JsonValueKind.Array ||
                    start != SolarComparisonBuilder.LocalMidnight(date, timeZone) ||
                    capture >= start || capture > now)
                {
                    throw new EnergyDataUnavailableException("invalid-solar-baseline");
                }

                var end = SolarComparisonBuilder.LocalMidnight(date.AddDays(1), timeZone);
                if (wh.GetArrayLength() != (int)(end - start).TotalHours)
                {
                    throw new EnergyDataUnavailableException("invalid-solar-baseline");
                }

                var hours = new List<Forecast>();
                var index = 0;
                foreach (var value in wh.EnumerateArray())
                {
                    if (value.ValueKind != JsonValueKind.Null)
                    {
                        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var energy) || energy < 0)
                        {
                            throw new EnergyDataUnavailableException("invalid-solar-baseline");
                        }

                        hours.Add(CreateSolarForecast(start.AddHours(index), energy / 1000m, capture));
                    }

                    index++;
                }

                if (hours.Count == 0)
                {
                    throw new EnergyDataUnavailableException("empty-solar-baseline");
                }

                if (date >= today.AddDays(-options.Solar.HistoryDays))
                {
                    snapshots.Add(new SolarForecastSnapshot(date, capture, hours));
                }
            }

            if (snapshots.Select(item => item.TargetDate).Distinct().Count() != snapshots.Count)
            {
                throw new EnergyDataUnavailableException("duplicate-solar-baseline");
            }

            return snapshots.ToArray();
        }, "SolarBaselineIssue", issues, cancellationToken);

        _solarDetails = new SolarAreaData(production, forecasts ?? [])
        {
            RemainingTodayKilowattHours = remaining?.Value,
            TomorrowKilowattHours = tomorrow?.Value,
            Weather = weather?.Hours ?? [],
            WeatherAttribution = weather is { Hours.Count: > 0 } ? weatherAttribution : null,
            CloudAttribution = cloudAttribution,
            ActualEnergy = actual ?? [],
            Baselines = baselines ?? [],
            ForecastRetrievedAtUtc = forecasts is null ? null : now,
            Issues = issues.Distinct().ToArray()
        };
        _solarDetailsExpireUtc = now.AddSeconds(options.Solar.RefreshSeconds);
        _solarConfiguration = solarConfiguration;
        return WithPowerHistory(_solarDetails, history);
    }

    private async Task<SolarSummaryValue> ReadSolarSummaryAsync(
        EnergyRuntimeOptions options, EnergyRole role, CancellationToken cancellationToken)
    {
        var state = await entityClient.ReadStateAsync(RequiredSolarEntity(options, role), cancellationToken);
        if (!decimal.TryParse(state.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            throw new EnergyDataUnavailableException("solar-summary-unavailable");
        }

        return new SolarSummaryValue(state.UnitOfMeasurement switch
        {
            "kWh" => value,
            "Wh" => value / 1000m,
            "MWh" => value * 1000m,
            _ => throw new EnergyDataUnavailableException("unsupported-solar-energy-unit")
        });
    }

    private async Task<IReadOnlyList<SolarWeatherHour>> ReadHourlyCloudCoverageAsync(
        string entityId, CancellationToken cancellationToken)
    {
        var response = await entityClient.ReadHourlyWeatherAsync(entityId, cancellationToken);
        if (!response.TryGetProperty(entityId, out var entity) || entity.ValueKind != JsonValueKind.Object ||
            !entity.TryGetProperty("forecast", out var periods) || periods.ValueKind != JsonValueKind.Array)
        {
            throw new EnergyDataUnavailableException("invalid-weather-cloud-forecast");
        }

        var hours = new List<SolarWeatherHour>();
        foreach (var period in periods.EnumerateArray())
        {
            if (period.ValueKind != JsonValueKind.Object || !period.TryGetProperty("datetime", out var timestamp) ||
                !TryParseExplicitOffset(timestamp, out var start))
            {
                throw new EnergyDataUnavailableException("invalid-weather-cloud-forecast");
            }

            var cloudCoverage = OptionalNumber(period, "cloud_coverage");
            if (cloudCoverage is < 0 or > 100)
            {
                throw new EnergyDataUnavailableException("invalid-weather-cloud-forecast");
            }

            hours.Add(new SolarWeatherHour(start, null, null, cloudCoverage));
        }

        if (hours.Count == 0 || !hours.Any(hour => hour.CloudCoveragePercent is not null) ||
            hours.Select(hour => hour.StartUtc).Distinct().Count() != hours.Count)
        {
            throw new EnergyDataUnavailableException("invalid-weather-cloud-forecast");
        }

        return hours;
    }

    private async Task<T?> ReadSolarPartAsync<T>(
        Func<Task<T>> read, string issue, List<string> issues, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await read();
        }
        catch (EnergyDataUnavailableException exception)
        {
            logger?.LogWarning("Solar data part {Part} unavailable ({DiagnosticCode}).", issue, exception.DiagnosticCode);
        }
        catch (HttpRequestException)
        {
            logger?.LogWarning("Solar data part {Part} request failed.", issue);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("Solar data part {Part} request timed out.", issue);
        }

        issues.Add(issue);
        return null;
    }

    private string RequiredSolarEntity(EnergyRuntimeOptions options, EnergyRole role) =>
        configuration.TryGetEntityId(options, role, out var id)
            ? id : throw new EnergyDataUnavailableException("solar-entity-mapping-missing");

    private static Forecast CreateSolarForecast(DateTimeOffset start, decimal kwh, DateTimeOffset retrievedAt) =>
        new(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, kwh, MeasurementUnit.KilowattHour,
            start, start.AddHours(1), "Home Assistant", null, retrievedAt);

    private static bool TryParseSolarTimestamp(string timestamp, out DateTimeOffset utc)
    {
        utc = default;
        if (!HasExplicitOffset(timestamp) ||
            !DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        utc = parsed.ToUniversalTime();
        return true;
    }

    private static decimal? OptionalNumber(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
        {
            throw new EnergyDataUnavailableException("invalid-solar-numeric-value");
        }

        return number;
    }

    private sealed record SolarSummaryValue(decimal Value);
    private sealed record SolarWeatherData(IReadOnlyList<SolarWeatherHour> Hours);
}
