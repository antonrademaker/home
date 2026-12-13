using System.Net;
using System.Text;
using System.Text.Json;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using HomeEnergyDashboard.Infrastructure.Data;
using Microsoft.Extensions.Configuration;

namespace HomeEnergyDashboard.Tests;

public sealed class HomeAssistantSolarTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Solar_reads_hourly_energy_weather_and_fixed_baselines_without_leaking_provider_data()
    {
        var handler = new SolarHandler();
        var source = CreateSource(handler);

        var data = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Empty(data.Issues);
        Assert.Equal(1500m, data.ProductionPower.Value);
        Assert.False(data.PowerHistoryUnavailable);
        Assert.Equal(60, data.PowerHistory.Count);
        Assert.Equal(new PowerSample(Now.AddMinutes(-59), null), data.PowerHistory[0]);
        Assert.Equal(new PowerSample(Now.AddMinutes(-20), 1310m), data.PowerHistory[^21]);
        Assert.Equal(new PowerSample(Now.AddMinutes(-1), 1500m), data.PowerHistory[^2]);
        Assert.Equal(new PowerSample(Now, null), data.PowerHistory[^1]);
        Assert.Equal(0.3m, data.Forecasts[0].Value);
        Assert.Equal(Now.AddMinutes(-30), data.Forecasts[0].PeriodStartUtc);
        Assert.Equal(1m, data.RemainingTodayKilowattHours);
        Assert.Equal(3m, data.TomorrowKilowattHours);
        Assert.Equal(10m, data.Weather[0].TemperatureCelsius);
        Assert.Equal(80m, data.Weather[0].CloudCoveragePercent);
        Assert.Equal(24, data.ActualEnergy.Count);
        Assert.Equal(0.8m, data.ActualEnergy.Sum(hour => hour.KilowattHours));
        Assert.Equal(1m, Assert.Single(Assert.Single(data.Baselines).Hours).Value);
        Assert.Null(data.Baselines[0].Hours[0].GeneratedAtUtc);
        Assert.DoesNotContain("private-unrelated", JsonSerializer.Serialize(data));
        Assert.DoesNotContain("Synthetic weather attribution", JsonSerializer.Serialize(data));
        Assert.DoesNotContain("synthetic-test-token", JsonSerializer.Serialize(data));
        Assert.Equal("wss://ha.example/api/websocket", handler.WebSocket.LastUri?.ToString());

        var comparison = Assert.Single(SolarComparisonBuilder.Build(data, Now, TimeZoneInfo.Utc));
        Assert.Equal(-0.2m, comparison.ErrorKilowattHours);
        Assert.Equal(-20m, comparison.ErrorPercent);

        var calls = handler.Calls;
        await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);
        Assert.Equal(calls + 1, handler.Calls);
    }

    [Fact]
    public async Task Weather_failure_does_not_hide_solar_forecast_or_actual_production()
    {
        var data = (SolarAreaData)await CreateSource(new SolarHandler(failWeather: true))
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Contains("SolarWeatherIssue", data.Issues);
        Assert.Empty(data.Weather);
        Assert.NotEmpty(data.Forecasts);
        Assert.NotEmpty(data.ActualEnergy);
        Assert.Equal(1500m, data.ProductionPower.Value);
    }

    [Fact]
    public async Task Primary_weather_attribution_is_attached_and_incomplete_settings_hide_only_weather()
    {
        var source = CreateSource(new SolarHandler(), out var configuration);
        configuration["Energy:Solar:WeatherAttribution:Name"] = "Example primary weather";
        configuration["Energy:Solar:WeatherAttribution:Url"] = "https://primary.example/";
        configuration["Energy:Solar:WeatherAttribution:LicenseUrl"] = "https://primary.example/licence";

        var before = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);
        Assert.Equal(new ForecastAttribution(
            "Example primary weather", new Uri("https://primary.example/"), new Uri("https://primary.example/licence")),
            before.WeatherAttribution);
        Assert.NotEmpty(before.Weather);

        configuration["Energy:Solar:WeatherAttribution:LicenseUrl"] = null;
        var after = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Contains("SolarWeatherAttributionIssue", after.Issues);
        Assert.Empty(after.Weather);
        Assert.Null(after.WeatherAttribution);
        Assert.NotEmpty(after.Forecasts);
        Assert.Equal(1500m, after.ProductionPower.Value);
    }

    [Fact]
    public async Task Separate_cloud_forecast_fills_missing_cloud_coverage_without_replacing_primary_weather()
    {
        var data = (SolarAreaData)await CreateSource(
            new SolarHandler(includeCloudForecast: true), includeCloudForecast: true)
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        var weather = Assert.Single(data.Weather);
        Assert.Equal(10m, weather.TemperatureCelsius);
        Assert.Equal("cloudy", weather.Condition);
        Assert.Equal(42m, weather.CloudCoveragePercent);
        Assert.Equal(new ForecastAttribution(
            "Example weather", new Uri("https://weather.example/"), new Uri("https://weather.example/licence")),
            data.CloudAttribution);
        Assert.DoesNotContain("SolarWeatherIssue", data.Issues);
        Assert.DoesNotContain("SolarCloudForecastIssue", data.Issues);

        var existingCoverage = (SolarAreaData)await CreateSource(
            new SolarHandler(includeCloudForecast: true, primaryCloudCoverage: true), includeCloudForecast: true)
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);
        Assert.Equal(80m, Assert.Single(existingCoverage.Weather).CloudCoveragePercent);
        Assert.Null(existingCoverage.CloudAttribution);
    }

    [Theory]
    [InlineData("Name", null)]
    [InlineData("Url", "javascript:alert(1)")]
    [InlineData("Url", "https://user:password@weather.example/")]
    [InlineData("Url", "https://weather.example/?token=synthetic")]
    [InlineData("LicenseUrl", "http://weather.example/licence")]
    public async Task Missing_or_invalid_attribution_disables_only_the_cloud_overlay(string field, string? value)
    {
        var source = CreateSource(new SolarHandler(includeCloudForecast: true), out var configuration, true);
        configuration[$"Energy:Solar:CloudAttribution:{field}"] = value;

        var data = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Contains("SolarCloudAttributionIssue", data.Issues);
        Assert.DoesNotContain("SolarWeatherIssue", data.Issues);
        Assert.Null(Assert.Single(data.Weather).CloudCoveragePercent);
        Assert.Equal(10m, data.Weather[0].TemperatureCelsius);
        Assert.Null(data.CloudAttribution);
        Assert.NotEmpty(data.Forecasts);
    }

    [Fact]
    public async Task Changing_cloud_attribution_invalidates_cached_overlay()
    {
        var source = CreateSource(new SolarHandler(includeCloudForecast: true), out var configuration, true);
        var before = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);
        Assert.NotNull(before.CloudAttribution);

        configuration["Energy:Solar:CloudAttribution:LicenseUrl"] = null;
        var after = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Contains("SolarCloudAttributionIssue", after.Issues);
        Assert.Null(after.CloudAttribution);
        Assert.Null(Assert.Single(after.Weather).CloudCoveragePercent);
    }

    [Fact]
    public async Task Cloud_forecast_failure_keeps_primary_weather_and_reports_only_cloud_issue()
    {
        var data = (SolarAreaData)await CreateSource(
            new SolarHandler(includeCloudForecast: true, failCloudWeather: true), includeCloudForecast: true)
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        var weather = Assert.Single(data.Weather);
        Assert.Equal(10m, weather.TemperatureCelsius);
        Assert.Null(weather.CloudCoveragePercent);
        Assert.DoesNotContain("SolarWeatherIssue", data.Issues);
        Assert.Contains("SolarCloudForecastIssue", data.Issues);
    }

    [Fact]
    public async Task Invalid_cloud_coverage_does_not_replace_primary_weather()
    {
        var data = (SolarAreaData)await CreateSource(
            new SolarHandler(includeCloudForecast: true, invalidCloudForecast: true), includeCloudForecast: true)
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        var weather = Assert.Single(data.Weather);
        Assert.Equal(10m, weather.TemperatureCelsius);
        Assert.Null(weather.CloudCoveragePercent);
        Assert.DoesNotContain("SolarWeatherIssue", data.Issues);
        Assert.Contains("SolarCloudForecastIssue", data.Issues);
    }

    [Theory]
    [InlineData(true, false, "SolarForecastIssue")]
    [InlineData(false, true, "SolarBaselineIssue")]
    public async Task Invalid_forecasts_and_late_baselines_are_explicitly_unavailable(
        bool invalidForecast, bool lateBaseline, string issue)
    {
        var data = (SolarAreaData)await CreateSource(new SolarHandler(
                invalidForecast: invalidForecast, lateBaseline: lateBaseline))
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Contains(issue, data.Issues);
        Assert.Equal(1500m, data.ProductionPower.Value);
        if (invalidForecast)
        {
            Assert.Empty(data.Forecasts);
        }
        else
        {
            Assert.Empty(data.Baselines);
        }
    }

    [Theory]
    [InlineData("weather", "SolarWeatherIssue")]
    [InlineData("statistics", "SolarActualIssue")]
    [InlineData("negative-statistics", "SolarActualIssue")]
    public async Task Malformed_optional_sources_report_their_issue_without_hiding_production(
        string invalidPart, string issue)
    {
        var data = (SolarAreaData)await CreateSource(new SolarHandler(invalidPart: invalidPart))
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Contains(issue, data.Issues);
        Assert.NotEmpty(data.Forecasts);
        Assert.Equal(1500m, data.ProductionPower.Value);
    }

    [Fact]
    public async Task Rejected_websocket_credentials_mark_weather_and_actuals_unavailable()
    {
        var data = (SolarAreaData)await CreateSource(new SolarHandler(webSocketToken: "other-token"))
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Contains("SolarWeatherIssue", data.Issues);
        Assert.Contains("SolarActualIssue", data.Issues);
        Assert.NotEmpty(data.Forecasts);
        Assert.Equal(1500m, data.ProductionPower.Value);
    }

    [Fact]
    public async Task Runtime_configuration_changes_invalidate_cached_solar_details()
    {
        var handler = new SolarHandler();
        var source = CreateSource(handler, out var configuration);
        await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);
        var calls = handler.Calls - handler.HistoryCalls;

        configuration["Energy:Solar:RefreshSeconds"] = "1200";
        await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Equal(calls * 2, handler.Calls - handler.HistoryCalls);
    }

    [Fact]
    public async Task History_failure_keeps_live_solar_readings_and_reports_history_unavailable()
    {
        var data = (SolarAreaData)await CreateSource(new SolarHandler(failHistory: true))
            .ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Equal(1500m, data.ProductionPower.Value);
        Assert.NotEmpty(data.Forecasts);
        Assert.True(data.PowerHistoryUnavailable);
        Assert.Empty(data.PowerHistory);
    }

    private static HomeAssistantEnergyDataSource CreateSource(SolarHandler handler) =>
        CreateSource(handler, out _);

    private static HomeAssistantEnergyDataSource CreateSource(
        SolarHandler handler, out IConfigurationRoot configuration) =>
        CreateSource(handler, out configuration, includeCloudForecast: false);

    private static HomeAssistantEnergyDataSource CreateSource(
        SolarHandler handler, bool includeCloudForecast) =>
        CreateSource(handler, out _, includeCloudForecast);

    private static HomeAssistantEnergyDataSource CreateSource(
        SolarHandler handler, out IConfigurationRoot configuration, bool includeCloudForecast)
    {
        var settings = new Dictionary<string, string?>
        {
                ["Energy:Mode"] = "HomeAssistant",
                ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
                ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
                ["Energy:ProviderCoverageConfirmed"] = "true",
                ["Energy:Solar:ForecastEntryId"] = "synthetic-entry",
                ["Energy:EntityMappings:SolarProductionPower"] = "sensor.synthetic_power",
                ["Energy:EntityMappings:SolarForecastRemainingToday"] = "sensor.synthetic_remaining",
                ["Energy:EntityMappings:SolarForecastTomorrow"] = "sensor.synthetic_tomorrow",
                ["Energy:EntityMappings:SolarProductionEnergy"] = "sensor.synthetic_energy",
                ["Energy:EntityMappings:SolarForecastSnapshots"] = "sensor.synthetic_archive",
                ["Energy:EntityMappings:WeatherForecast"] = "weather.synthetic"
        };
        if (includeCloudForecast)
        {
            settings["Energy:EntityMappings:WeatherCloudForecast"] = "weather.synthetic_cloud";
            settings["Energy:Solar:CloudAttribution:Name"] = "Example weather";
            settings["Energy:Solar:CloudAttribution:Url"] = "https://weather.example/";
            settings["Energy:Solar:CloudAttribution:LicenseUrl"] = "https://weather.example/licence";
        }

        configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var runtime = new EnergyRuntimeConfiguration(configuration);
        var clock = new FixedTimeProvider();
        return new HomeAssistantEnergyDataSource(
            new HomeAssistantEntityClient(new HttpClient(handler), runtime, clock, handler.WebSocket), runtime, clock);
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class SolarHandler(
        bool failWeather = false, bool invalidForecast = false, bool lateBaseline = false,
        string? invalidPart = null, string webSocketToken = "synthetic-test-token",
        bool failHistory = false, bool includeCloudForecast = false, bool failCloudWeather = false,
        bool primaryCloudCoverage = false, bool invalidCloudForecast = false) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public int HistoryCalls { get; private set; }

        public FakeHomeAssistantWebSocket WebSocket { get; } = new(webSocketToken, command =>
        {
            switch (command.GetProperty("type").GetString())
            {
                case "weather/subscribe_forecast":
                    Assert.Equal("hourly", command.GetProperty("forecast_type").GetString());
                    if (command.GetProperty("entity_id").GetString() == "weather.synthetic_cloud")
                    {
                        if (failCloudWeather)
                        {
                            return [new { id = 1, type = "result", success = false, error = new { code = "unavailable" } }];
                        }

                        return
                        [
                            new { id = 1, type = "result", success = true, result = (object?)null },
                            new
                            {
                                id = 1, type = "event",
                                @event = new
                                {
                                    type = "hourly",
                                    forecast = new[]
                                    {
                                        new { datetime = "2026-12-03T11:00:00+01:00",
                                            cloud_coverage = invalidCloudForecast ? 101m : 42m },
                                        new { datetime = "2026-12-03T11:00:00Z", cloud_coverage = 68m }
                                    }
                                }
                            }
                        ];
                    }

                    Assert.Equal("weather.synthetic", command.GetProperty("entity_id").GetString());
                    if (failWeather)
                    {
                        return [new { id = 1, type = "result", success = false, error = new { code = "unauthorized" } }];
                    }

                    return
                    [
                        new { id = 1, type = "result", success = true, result = (object?)null },
                        new
                        {
                            id = 1, type = "event",
                            @event = invalidPart == "weather"
                                ? (object)new { type = "hourly" }
                                : new
                                {
                                    type = "hourly",
                                    forecast = new[]
                                    {
                                        new { datetime = "2026-12-03T10:00:00Z", temperature = 50m,
                                            condition = "cloudy",
                                            cloud_coverage = includeCloudForecast && !primaryCloudCoverage ? (decimal?)null : 80m,
                                            unrelated = "private-unrelated" }
                                    }
                                }
                        }
                    ];
                case "recorder/statistics_during_period":
                    Assert.Equal("sensor.synthetic_energy", command.GetProperty("statistic_ids")[0].GetString());
                    Assert.Equal("kWh", command.GetProperty("units").GetProperty("energy").GetString());
                    Assert.Equal("change", command.GetProperty("types")[0].GetString());
                    if (invalidPart == "statistics")
                    {
                        return [new { id = 1, type = "result", success = true,
                            result = new Dictionary<string, object> { ["sensor.synthetic_energy"] = new { } } }];
                    }

                    var start = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
                    var periods = Enumerable.Range(0, 24)
                        .Select(hour => new
                        {
                            start = start.AddHours(hour).ToUnixTimeMilliseconds(),
                            end = start.AddHours(hour + 1).ToUnixTimeMilliseconds(),
                            change = hour == 10 ? invalidPart == "negative-statistics" ? -1m : 0.8m : 0m
                        })
                        .Append(new
                        {
                            start = Now.AddMinutes(-30).ToUnixTimeMilliseconds(),
                            end = Now.AddMinutes(30).ToUnixTimeMilliseconds(),
                            change = 9m
                        });
                    return [new { id = 1, type = "result", success = true,
                        result = new Dictionary<string, object> { ["sensor.synthetic_energy"] = periods } }];
                default:
                    throw new InvalidOperationException("Unexpected websocket command");
            }
        });

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("synthetic-test-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/api/history/period/", StringComparison.Ordinal))
            {
                HistoryCalls++;
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Contains("filter_entity_id=sensor.synthetic_power", request.RequestUri.Query);
                Assert.Contains("significant_changes_only=0", request.RequestUri.Query);
                if (failHistory)
                {
                    return new HttpResponseMessage(HttpStatusCode.Forbidden);
                }
                return Response(new[]
                {
                    Enumerable.Range(0, 20).Select(index => new
                    {
                        entity_id = "sensor.synthetic_power",
                        state = (1.31m + index * 0.01m).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        last_updated = Now.AddMinutes(index - 20).ToString("O"),
                        attributes = new { unit_of_measurement = "kW", unrelated = "private-unrelated" }
                    }).ToArray()
                });
            }
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("?return_response", request.RequestUri.Query);
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                switch (path)
                {
                    case "/api/services/forecast_solar/get_forecast":
                        Assert.Equal("hourly", root.GetProperty("resolution").GetString());
                        return Response(new
                        {
                            service_response = new
                            {
                                wh_period = new Dictionary<string, object>
                                {
                                    ["2026-12-03T11:00:00+01:00"] = invalidForecast ? "bad" : 300m
                                }
                            }
                        });
                }
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            return path switch
            {
                "/api/states/sensor.synthetic_power" => Response(new { state = "1.5", attributes = new { unit_of_measurement = "kW" } }),
                "/api/states/sensor.synthetic_remaining" => Response(new { state = "1000", attributes = new { unit_of_measurement = "Wh" } }),
                "/api/states/sensor.synthetic_tomorrow" => Response(new { state = "3", attributes = new { unit_of_measurement = "kWh" } }),
                "/api/states/weather.synthetic" => Response(new
                {
                    state = "cloudy", attributes = new { temperature_unit = "°F", attribution = "Synthetic weather attribution" }
                }),
                "/api/states/sensor.synthetic_archive" => Response(new
                {
                    state = "2026-12-01",
                    attributes = new
                    {
                        snapshots = new[]
                        {
                            new
                            {
                                date = "2026-12-02",
                                captured_at = lateBaseline ? "2026-12-02T12:00:00Z" : "2026-12-01T20:00:00Z",
                                start_utc = "2026-12-02T00:00:00Z",
                                wh = Enumerable.Range(0, 24).Select(hour => hour == 10 ? (decimal?)1000 : null)
                            }
                        },
                        unrelated = "private-unrelated"
                    }
                }),
                _ => throw new InvalidOperationException($"Unexpected request: {path}")
            };
        }

        private static HttpResponseMessage Response(object body) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
    }
}
