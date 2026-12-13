using System.Net;
using System.Text;
using System.Text.Json;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using HomeEnergyDashboard.Infrastructure.Data;
using Microsoft.Extensions.Configuration;

namespace HomeEnergyDashboard.Tests;

public sealed class HomeAssistantEntityClientTests
{
    [Fact]
    public async Task Read_state_uses_get_and_keeps_credentials_and_unrelated_attributes_out_of_result()
    {
        const string token = "synthetic-test-token";
        var handler = new CallbackHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/states/sensor.synthetic_grid", request.RequestUri?.AbsolutePath);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(token, request.Headers.Authorization?.Parameter);
            return JsonResponse("""
                {
                  "state": "1.25",
                  "attributes": {
                    "unit_of_measurement": "kW",
                    "prices": [
                      {
                        "from": "2026-12-03T12:00:00+01:00",
                        "till": "2026-12-03T12:15:00+01:00",
                        "price": 0.275
                      }
                    ],
                    "unrelated": "not returned"
                  },
                  "last_updated": "2026-12-03T10:00:00+00:00"
                }
                """);
        });
        var client = CreateEntityClient(handler, token);

        var state = await client.ReadStateAsync("sensor.synthetic_grid", CancellationToken.None);
        var serialized = JsonSerializer.Serialize(state);

        Assert.Equal("1.25", state.State);
        Assert.Equal("kW", state.UnitOfMeasurement);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero), state.LastUpdatedUtc);
        Assert.True(state.PriceIntervalsAttribute is { ValueKind: JsonValueKind.Array });
        Assert.DoesNotContain(token, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("not returned", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_state_retries_transient_server_errors_only_a_bounded_number_of_times()
    {
        var handler = new CallbackHandler((_, attempt) =>
            attempt <= 2
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : JsonResponse("""{"state":"0","attributes":{"unit_of_measurement":"W"}}"""));
        var client = CreateEntityClient(handler, "synthetic-test-token");

        var state = await client.ReadStateAsync("sensor.synthetic_grid", CancellationToken.None);

        Assert.Equal("0", state.State);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task Read_state_does_not_include_provider_payload_in_failure()
    {
        const string providerPayload = "private-provider-detail";
        var handler = new CallbackHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(providerPayload)
            });
        var client = CreateEntityClient(handler, "synthetic-test-token");

        var error = await Assert.ThrowsAsync<EnergyDataUnavailableException>(
            () => client.ReadStateAsync("sensor.synthetic_grid", CancellationToken.None));

        Assert.Equal("home-assistant-http-500", error.DiagnosticCode);
        Assert.DoesNotContain(providerPayload, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_role_mapping_returns_unavailable_without_an_extra_request()
    {
        var handler = new CallbackHandler((_, _) =>
            JsonResponse("""{"state":"50","attributes":{"unit_of_measurement":"W"}}"""));
        var configuration = CreateRuntime(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:EntityMappings:GridImportPower"] = "sensor.synthetic_grid_import"
        });
        var source = new HomeAssistantEnergyDataSource(
            CreateEntityClient(handler, "synthetic-test-token"),
            configuration,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero)));

        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);

        Assert.Equal(1, handler.Calls);
        Assert.Equal(MeasurementAvailability.Unavailable, grid.ExportPower.Availability);
        Assert.Null(grid.ExportPower.Value);
    }

    [Fact]
    public async Task Home_assistant_power_units_are_normalized_before_leaving_the_adapter()
    {
        var handler = new CallbackHandler((_, _) =>
            JsonResponse("""{"state":"1.25","attributes":{"unit_of_measurement":"kW"}}"""));
        var configuration = CreateRuntime(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:EntityMappings:GridImportPower"] = "sensor.synthetic_grid_import"
        });
        var source = new HomeAssistantEnergyDataSource(
            CreateEntityClient(handler, "synthetic-test-token"),
            configuration,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero)));

        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);

        Assert.Equal(1250m, grid.ImportPower.Value);
        Assert.Equal(MeasurementUnit.Watt, grid.ImportPower.Unit);
    }

    [Fact]
    public async Task Home_assistant_price_intervals_preserve_boundaries_basis_and_negative_values()
    {
        const string token = "synthetic-test-token";
        var handler = new CallbackHandler((_, _) =>
            JsonResponse("""
                {
                  "state": "0.245",
                  "attributes": {
                    "unit_of_measurement": "€/kWh",
                    "prices": [
                      {
                        "from": "2026-12-03T13:15:00+01:00",
                        "till": "2026-12-03T13:30:00+01:00",
                        "price": 0.245
                      },
                      {
                        "from": "2026-12-03T13:30:00+01:00",
                        "till": "2026-12-03T13:45:00+01:00",
                        "price": -0.012
                      },
                      {
                        "from": "2026-12-03T13:45:00+01:00",
                        "till": "2026-12-03T14:45:00+01:00",
                        "price": 0.317
                      }
                    ]
                  },
                  "last_updated": "2026-12-03T13:19:00+01:00"
                }
                """));
        var now = new DateTimeOffset(2026, 12, 3, 12, 20, 0, TimeSpan.Zero);
        var configuration = CreateRuntime(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = token,
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:PricingBasis"] = "MarketPreview",
            ["Energy:EntityMappings:ElectricityPriceIntervals"] = "sensor.synthetic_frank_prices"
        });
        var source = new HomeAssistantEnergyDataSource(
            CreateEntityClient(handler, token),
            configuration,
            new FixedTimeProvider(now));

        var data = (PriceAreaData)await source.ReadAreaAsync(EnergyArea.Prices, CancellationToken.None);

        Assert.Equal(3, data.Intervals.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 12, 15, 0, TimeSpan.Zero), data.Intervals[0].StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 12, 30, 0, TimeSpan.Zero), data.Intervals[0].EndUtc);
        Assert.Equal(0.245m, data.Intervals[0].ValuePerKilowattHour);
        Assert.Equal(-0.012m, data.Intervals[1].ValuePerKilowattHour);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 12, 45, 0, TimeSpan.Zero), data.Intervals[2].StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 13, 45, 0, TimeSpan.Zero), data.Intervals[2].EndUtc);
        Assert.Equal(0.317m, data.Intervals[2].ValuePerKilowattHour);
        Assert.Equal("EUR", data.Intervals[0].Currency);
        Assert.Equal(PricingBasis.MarketPreview, data.Intervals[0].PricingBasis);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 12, 19, 0, TimeSpan.Zero), data.Intervals[0].SourceTimestampUtc);
        Assert.Equal(now, data.Intervals[0].RetrievedAtUtc);
        Assert.Equal(now.AddHours(24), data.ExpectedThroughUtc);
        Assert.Equal(data.Intervals[2].EndUtc, data.PublishedThroughUtc);
    }

    [Fact]
    public async Task Home_assistant_price_intervals_without_explicit_timezone_are_unavailable()
    {
        const string token = "synthetic-test-token";
        var handler = new CallbackHandler((_, _) =>
            JsonResponse("""
                {
                  "state": "0.245",
                  "attributes": {
                    "unit_of_measurement": "€/kWh",
                    "prices": [
                      {
                        "from": "2026-12-03T13:15:00",
                        "till": "2026-12-03T13:30:00+01:00",
                        "price": 0.245
                      }
                    ]
                  }
                }
                """));
        var configuration = CreateRuntime(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = token,
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:PricingBasis"] = "MarketPreview",
            ["Energy:EntityMappings:ElectricityPriceIntervals"] = "sensor.synthetic_frank_prices"
        });
        var source = new HomeAssistantEnergyDataSource(
            CreateEntityClient(handler, token),
            configuration,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 20, 0, TimeSpan.Zero)));

        var error = await Assert.ThrowsAsync<EnergyDataUnavailableException>(
            () => source.ReadAreaAsync(EnergyArea.Prices, CancellationToken.None));

        Assert.Equal("invalid-price-interval", error.DiagnosticCode);
    }

    [Theory]
    [InlineData("Valid")]
    [InlineData("Unconfigured")]
    [InlineData("PurchaseMapping")]
    [InlineData("Unavailable")]
    [InlineData("BadUnit")]
    [InlineData("Overlapping")]
    [InlineData("Failed")]
    public async Task Home_assistant_export_compensation_is_optional_and_independent_of_purchase_prices(string scenario)
    {
        const string token = "synthetic-test-token";
        const string exportEntity = "sensor.synthetic_export_prices";
        const string purchaseEntity = "sensor.synthetic_purchase_prices";
        var exportRequests = 0;
        var handler = new CallbackHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/states/sensor.synthetic_import")
            {
                return JsonResponse("""{"state":"142","attributes":{"unit_of_measurement":"W"}}""");
            }

            Assert.Equal($"/api/states/{exportEntity}", request.RequestUri.AbsolutePath);
            exportRequests++;
            if (scenario == "Failed")
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            }

            var state = scenario == "Unavailable" ? "unavailable" : "0.12";
            var unit = scenario == "BadUnit" ? "W" : "€/kWh";
            var middleStart = scenario == "Overlapping" ? "13:25" : "13:30";
            return JsonResponse($$"""
                {
                  "state": "{{state}}",
                  "attributes": {
                    "unit_of_measurement": "{{unit}}",
                    "prices": [
                      {"from":"2026-12-03T13:45:00+01:00","till":"2026-12-03T14:00:00+01:00","price":-0.02},
                      {"from":"2026-12-03T13:15:00+01:00","till":"2026-12-03T13:30:00+01:00","price":0.12},
                      {"from":"2026-12-03T{{middleStart}}:00+01:00","till":"2026-12-03T13:45:00+01:00","price":0}
                    ]
                  }
                }
                """);
        });
        var settings = new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = token,
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:EntityMappings:GridImportPower"] = "sensor.synthetic_import",
            ["Energy:EntityMappings:ElectricityPriceIntervals"] = purchaseEntity
        };
        if (scenario != "Unconfigured")
        {
            settings["Energy:EntityMappings:GridExportPriceIntervals"] =
                scenario == "PurchaseMapping" ? purchaseEntity : exportEntity;
        }

        var now = new DateTimeOffset(2026, 12, 3, 12, 20, 0, TimeSpan.Zero);
        var source = new HomeAssistantEnergyDataSource(
            CreateEntityClient(handler, token), CreateRuntime(settings), new FixedTimeProvider(now));
        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);

        Assert.Equal(142m, grid.ImportPower.Value);
        Assert.Equal(scenario is "Unconfigured" or "PurchaseMapping" ? 0 : 1, exportRequests);
        if (scenario == "Valid")
        {
            Assert.Collection(grid.ExportCompensation,
                interval => Assert.Equal(new(now.AddMinutes(-5), now.AddMinutes(10), 0.12m), interval),
                interval => Assert.Equal(new(now.AddMinutes(10), now.AddMinutes(25), 0m), interval),
                interval => Assert.Equal(new(now.AddMinutes(25), now.AddMinutes(40), -0.02m), interval));
        }
        else
        {
            Assert.Empty(grid.ExportCompensation);
        }
    }

    private static HomeAssistantEntityClient CreateEntityClient(CallbackHandler handler, string token) =>
        new(
            new HttpClient(handler),
            CreateRuntime(new Dictionary<string, string?>
            {
                ["Energy:Mode"] = "HomeAssistant",
                ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
                ["Energy:HomeAssistant:Token"] = token,
                ["Energy:ProviderCoverageConfirmed"] = "true"
            }),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero)));

    [Fact]
    public async Task Grid_history_aligns_recorded_states_normalizes_units_and_includes_delayed_recorder_writes()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
        var historyCalls = 0;
        var handler = new CallbackHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/api/states/", StringComparison.Ordinal))
            {
                return JsonResponse("""{"state":"0","attributes":{"unit_of_measurement":"W"}}""");
            }

            historyCalls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Contains("filter_entity_id=sensor.synthetic_import%2Csensor.synthetic_export", request.RequestUri.Query);
            Assert.Contains("significant_changes_only=0", request.RequestUri.Query);
            Assert.DoesNotContain("minimal_response", request.RequestUri.Query);
            var start = DateTimeOffset.Parse(Uri.UnescapeDataString(request.RequestUri.AbsolutePath.Split('/')[4]));
            object State(string entity, DateTimeOffset at, string value, string unit) => new
            {
                entity_id = entity,
                state = value,
                last_updated = at.ToString("O"),
                attributes = new { unit_of_measurement = unit, unrelated = "not returned" }
            };
            var firstMinute = now.AddMinutes(historyCalls == 1 ? -59 : -58);
            Assert.Equal(firstMinute.AddTicks(-10), start);
            Assert.DoesNotContain("skip_initial_state", request.RequestUri.Query);
            var imports = new List<object>
            {
                State("sensor.synthetic_import", start, historyCalls == 1 ? "0" : "200", "W")
            };
            if (historyCalls == 1)
            {
                imports.Add(State("sensor.synthetic_import", firstMinute, "200", "W"));
            }
            imports.AddRange(Enumerable.Range(0, 20).Select(index => State("sensor.synthetic_import", now.AddMinutes(index - 20),
                index == 17 ? "unavailable" : index >= 18 ? "0" : "0.5", "kW")));

            var exports = new List<object>
            {
                State("sensor.synthetic_export", start, "0", "W"),
                State("sensor.synthetic_export", now.AddMinutes(-2), "0.25", "kW"),
                State("sensor.synthetic_export", now.AddMinutes(-1), "0.15", "kW")
            };
            if (historyCalls == 2)
            {
                exports.Add(State("sensor.synthetic_export", now.AddSeconds(-30), "300", "W"));
                exports.Add(State("sensor.synthetic_export", now.AddSeconds(30), "0", "W"));
                imports.Add(State("sensor.synthetic_import", now.AddSeconds(30), "600", "W"));
            }

            return JsonResponse(JsonSerializer.Serialize(new[] { imports, exports }));
        });
        var runtime = CreateRuntime(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:EntityMappings:GridImportPower"] = "sensor.synthetic_import",
            ["Energy:EntityMappings:GridExportPower"] = "sensor.synthetic_export"
        });
        var source = new HomeAssistantEnergyDataSource(new HomeAssistantEntityClient(new HttpClient(handler), runtime, clock), runtime, clock);

        var first = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);
        Assert.False(first.PowerHistoryUnavailable);
        Assert.Equal(60, first.NetPowerHistory.Count);
        Assert.Equal(new PowerSample(now.AddMinutes(-59), 200m), first.NetPowerHistory[0]);
        Assert.Equal(new PowerSample(now.AddMinutes(-58), 200m), first.NetPowerHistory[1]);
        Assert.Equal(new PowerSample(now.AddMinutes(-20), 500m), first.NetPowerHistory[^21]);
        Assert.Null(first.NetPowerHistory[^4].Watts);
        Assert.Equal(-250m, first.NetPowerHistory[^3].Watts);
        Assert.Equal(-150m, first.NetPowerHistory[^2].Watts);
        Assert.Equal(new PowerSample(now, null), first.NetPowerHistory[^1]);
        Assert.DoesNotContain("not returned", JsonSerializer.Serialize(first));
        Assert.DoesNotContain("synthetic-test-token", JsonSerializer.Serialize(first));
        Assert.Equal(1, historyCalls);

        clock.Now = now.AddMinutes(1);
        var next = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);
        Assert.Equal(60, next.NetPowerHistory.Count);
        Assert.Equal(new PowerSample(now.AddMinutes(-58), 200m), next.NetPowerHistory[0]);
        Assert.Equal(new PowerSample(now.AddMinutes(1), null), next.NetPowerHistory[^1]);
        Assert.Equal(new PowerSample(now, 150m), next.NetPowerHistory[^2]);
        Assert.Equal(new PowerSample(now.AddMinutes(-1), -225m), next.NetPowerHistory[^3]);
        Assert.Equal(2, historyCalls);
        Assert.Null(next.NetPower);
    }

    [Theory]
    [InlineData("-0.42", "kW", -420)]
    [InlineData("unavailable", "W", null)]
    public async Task Mapped_net_grid_sensor_is_used_for_current_value_and_history_without_import_export_alignment(
        string currentState, string currentUnit, int? expectedWatts)
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);
        var historyCalls = 0;
        var handler = new CallbackHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/api/states/", StringComparison.Ordinal))
            {
                return path.EndsWith("sensor.synthetic_net", StringComparison.Ordinal)
                    ? JsonResponse(JsonSerializer.Serialize(new
                    {
                        state = currentState,
                        attributes = new { unit_of_measurement = currentUnit }
                    }))
                    : JsonResponse("""{"state":"100","attributes":{"unit_of_measurement":"W"}}""");
            }

            historyCalls++;
            Assert.Contains("filter_entity_id=sensor.synthetic_net", request.RequestUri.Query);
            Assert.DoesNotContain("synthetic_import", request.RequestUri.Query);
            Assert.DoesNotContain("synthetic_export", request.RequestUri.Query);
            var start = DateTimeOffset.Parse(Uri.UnescapeDataString(path.Split('/')[4]));
            object State(DateTimeOffset at, string value, string unit) => new
            {
                entity_id = "sensor.synthetic_net",
                state = value,
                last_updated = at.ToString("O"),
                attributes = new { unit_of_measurement = unit }
            };
            return JsonResponse(JsonSerializer.Serialize(new[]
            {
                new[]
                {
                    State(start, "150", "W"),
                    State(now.AddMinutes(-3), "-0.25", "kW"),
                    State(now.AddMinutes(-2), "unavailable", "W"),
                    State(now.AddMinutes(-1), "80", "W")
                }
            }));
        });
        var clock = new FixedTimeProvider(now);
        var source = CreateReadingsSource(handler, clock, new Dictionary<string, string>
        {
            ["GridImportPower"] = "sensor.synthetic_import",
            ["GridExportPower"] = "sensor.synthetic_export",
            ["GridNetPower"] = "sensor.synthetic_net"
        });

        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);

        Assert.Equal(1, historyCalls);
        Assert.NotNull(grid.NetPower);
        Assert.Equal(expectedWatts, (int?)grid.NetPower.Value);
        Assert.Equal(MeasurementUnit.Watt, grid.NetPower.Unit);
        Assert.Equal(expectedWatts is null ? MeasurementAvailability.Unavailable : MeasurementAvailability.Available,
            grid.NetPower.Availability);
        Assert.Equal(100m, grid.ImportPower.Value);
        Assert.Equal(100m, grid.ExportPower.Value);
        Assert.False(grid.PowerHistoryUnavailable);
        Assert.Equal(60, grid.NetPowerHistory.Count);
        Assert.Equal(new PowerSample(now.AddMinutes(-59), 150m), grid.NetPowerHistory[0]);
        Assert.Equal(new PowerSample(now.AddMinutes(-4), 150m), grid.NetPowerHistory[^5]);
        Assert.Equal(new PowerSample(now.AddMinutes(-3), -250m), grid.NetPowerHistory[^4]);
        Assert.Equal(new PowerSample(now.AddMinutes(-2), null), grid.NetPowerHistory[^3]);
        Assert.Equal(new PowerSample(now.AddMinutes(-1), 80m), grid.NetPowerHistory[^2]);
        Assert.Equal(new PowerSample(now, null), grid.NetPowerHistory[^1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Solar_history_holds_values_and_time_weights_known_periods_without_replacing_current_availability(bool hasHistory)
    {
        var currentMinute = new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);
        var now = currentMinute.AddSeconds(30);
        var handler = new CallbackHandler((request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.StartsWith("/api/history/", StringComparison.Ordinal))
            {
                return JsonResponse(hasHistory
                    ? """{"state":"unavailable","attributes":{"unit_of_measurement":"W"}}"""
                    : """{"state":"100","attributes":{"unit_of_measurement":"W"}}""");
            }

            var start = DateTimeOffset.Parse(Uri.UnescapeDataString(request.RequestUri.AbsolutePath.Split('/')[4]));
            Assert.Equal(currentMinute.AddMinutes(-59).AddTicks(-10), start);
            if (!hasHistory)
            {
                return JsonResponse("[]");
            }

            object State(DateTimeOffset at, string value) =>
                new { entity_id = "sensor.synthetic_solar", state = value, last_updated = at.ToString("O"),
                    attributes = new { unit_of_measurement = "W" } };
            return JsonResponse(JsonSerializer.Serialize(new[]
            {
                new[] { State(start, "700"), State(currentMinute.AddMinutes(-2), "unavailable"),
                    State(currentMinute.AddMinutes(-1), "100"), State(currentMinute.AddSeconds(-30), "400"),
                    State(currentMinute.AddSeconds(-15), "unknown"), State(currentMinute, "300"),
                    State(currentMinute.AddSeconds(10), "600") }
            }));
        });
        var runtime = CreateRuntime(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:EntityMappings:SolarProductionPower"] = "sensor.synthetic_solar"
        });
        var clock = new FixedTimeProvider(now);
        var source = new HomeAssistantEnergyDataSource(
            new HomeAssistantEntityClient(new HttpClient(handler), runtime, clock), runtime, clock);

        var solar = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Equal(hasHistory ? MeasurementAvailability.Unavailable : MeasurementAvailability.Available,
            solar.ProductionPower.Availability);
        Assert.Equal(hasHistory ? (decimal?)null : 100m, solar.ProductionPower.Value);
        Assert.False(solar.PowerHistoryUnavailable);
        // Empty history and the unavailable interval remain gaps, not measured zero power.
        decimal? Expected(int index) => !hasHistory ? null : index switch
        {
            57 => null,
            58 => 200m,
            59 => 500m,
            _ => 700m
        };
        Assert.Equal(Enumerable.Range(0, 60).Select(index => new PowerSample(
            currentMinute.AddMinutes(index - 59), Expected(index))), solar.PowerHistory);
    }

    [Fact]
    public async Task Energy_today_sums_meters_per_complete_hour_and_derives_directly_used_solar()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);
        var midnight = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        object Periods(int hours, Func<int, decimal> change) => Enumerable.Range(0, hours).Select(hour => new
        {
            start = midnight.AddHours(hour).ToUnixTimeMilliseconds(),
            end = midnight.AddHours(hour + 1).ToUnixTimeMilliseconds(),
            change = change(hour)
        }).ToArray();
        var statisticsCalls = 0;
        var webSocket = new FakeHomeAssistantWebSocket("synthetic-test-token", command =>
        {
            statisticsCalls++;
            Assert.Equal("recorder/statistics_during_period", command.GetProperty("type").GetString());
            Assert.Equal(midnight, DateTimeOffset.Parse(command.GetProperty("start_time").GetString()!));
            Assert.Equal(
                ["sensor.synthetic_import_1", "sensor.synthetic_import_2", "sensor.synthetic_export", "sensor.synthetic_solar_energy"],
                command.GetProperty("statistic_ids").EnumerateArray().Select(id => id.GetString()));
            return [new { id = 1, type = "result", success = true, result = new Dictionary<string, object>
            {
                ["sensor.synthetic_import_1"] = Periods(10, _ => 0.2m),
                ["sensor.synthetic_import_2"] = Periods(9, _ => 0.1m),
                ["sensor.synthetic_export"] = Periods(10, hour => hour == 8 ? 0.3m : 0m),
                ["sensor.synthetic_solar_energy"] = Periods(9, hour => hour == 8 ? 0.5m : hour == 7 ? 0.1m : 0m)
            } }];
        });
        var handler = new CallbackHandler((request, _) => request.RequestUri!.AbsolutePath.StartsWith("/api/states/", StringComparison.Ordinal)
            ? JsonResponse("""{"state":"0","attributes":{"unit_of_measurement":"W"}}""")
            : JsonResponse("[]"));
        var runtime = CreateRuntime(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:EntityMappings:GridImportPower"] = "sensor.synthetic_import",
            ["Energy:EntityMappings:GridExportPower"] = "sensor.synthetic_export_power",
            ["Energy:EntityMappings:SolarProductionEnergy"] = "sensor.synthetic_solar_energy",
            ["Energy:EnergyUsage:ImportEntities:0"] = "sensor.synthetic_import_1",
            ["Energy:EnergyUsage:ImportEntities:1"] = "sensor.synthetic_import_2",
            ["Energy:EnergyUsage:ExportEntities:0"] = "sensor.synthetic_export"
        });
        var clock = new FixedTimeProvider(now);
        var source = new HomeAssistantEnergyDataSource(
            new HomeAssistantEntityClient(new HttpClient(handler), runtime, clock, webSocket), runtime, clock);

        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);
        await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);

        Assert.True(grid.EnergyTodayConfigured);
        Assert.False(grid.EnergyTodayUnavailable);
        Assert.Equal(9, grid.EnergyToday.Count);
        Assert.Equal(new EnergyUsageHour(midnight.AddHours(8), 0.3m, 0.3m, 0.5m), grid.EnergyToday[8]);
        Assert.Equal(0.2m, grid.EnergyToday[8].SolarUsedKilowattHours);
        Assert.Equal(0.1m, grid.EnergyToday[7].SolarUsedKilowattHours);
        Assert.Equal(1, statisticsCalls);
    }

    private static EnergyRuntimeConfiguration CreateRuntime(IDictionary<string, string?> values) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Theory]
    [InlineData("MW", "2026-12-03T10:20:00Z", "sensor.synthetic_import")]
    [InlineData("W", "2026-12-03T10:20:00", "sensor.synthetic_import")]
    [InlineData("W", "2026-12-03T10:20:00Z", "sensor.unrelated")]
    public async Task Invalid_history_does_not_hide_current_grid_readings(string unit, string timestamp, string entity)
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);
        var handler = new CallbackHandler((request, _) =>
            request.RequestUri!.AbsolutePath.StartsWith("/api/history/", StringComparison.Ordinal)
                ? JsonResponse(JsonSerializer.Serialize(new[]
                {
                    new[] { new { entity_id = entity, state = "1", last_updated = timestamp,
                        attributes = new { unit_of_measurement = unit, unrelated = "not returned" } } }
                }))
                : JsonResponse("""{"state":"0","attributes":{"unit_of_measurement":"W"}}"""));
        var runtime = CreateRuntime(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "true",
            ["Energy:EntityMappings:GridImportPower"] = "sensor.synthetic_import",
            ["Energy:EntityMappings:GridExportPower"] = "sensor.synthetic_export"
        });
        var clock = new FixedTimeProvider(now);
        var source = new HomeAssistantEnergyDataSource(
            new HomeAssistantEntityClient(new HttpClient(handler), runtime, clock), runtime, clock);

        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);

        Assert.Equal(0m, grid.ImportPower.Value);
        Assert.True(grid.PowerHistoryUnavailable);
        Assert.Empty(grid.NetPowerHistory);
        Assert.DoesNotContain("not returned", JsonSerializer.Serialize(grid));
    }

    [Fact]
    public async Task Weather_keeps_zero_rain_and_cooling_advice_when_temperature_request_fails()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var handler = new CallbackHandler((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/states/sensor.synthetic_temperature" => new HttpResponseMessage(HttpStatusCode.NotFound),
            "/api/states/sensor.synthetic_rain" => JsonResponse("""{"state":"0","attributes":{"unit_of_measurement":"mm/h"}}"""),
            "/api/states/binary_sensor.synthetic_cooling" => JsonResponse("""{"state":"off","attributes":{}}"""),
            _ => JsonResponse("[]")
        });
        var source = CreateReadingsSource(handler, new FixedTimeProvider(now), new()
        {
            ["OutsideTemperature"] = "sensor.synthetic_temperature",
            ["RainRate"] = "sensor.synthetic_rain",
            ["OpenWindowsForCooling"] = "binary_sensor.synthetic_cooling"
        });

        var weather = (WeatherAreaData)await source.ReadAreaAsync(EnergyArea.Weather, CancellationToken.None);

        Assert.Equal(MeasurementAvailability.Unavailable, weather.OutsideTemperature.Availability);
        Assert.Equal(0m, weather.RainRate.Value);
        Assert.Equal(0m, weather.OpenWindowsForCooling.Value);
        Assert.True(weather.TemperatureHistoryUnavailable);
        Assert.True(weather.RainHistoryUnavailable);
    }

    [Fact]
    public async Task Weather_reads_cooling_advice_inputs_and_keeps_failed_inputs_as_unavailable()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var handler = new CallbackHandler((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/states/sensor.synthetic_indoor" => JsonResponse("""{"state":"22.4","attributes":{"unit_of_measurement":"°C","friendly_name":"Indoor","unrelated":"not returned"}}"""),
            "/api/states/binary_sensor.synthetic_forecast" => JsonResponse("""{"state":"unknown","attributes":{"friendly_name":"Forecast"}}"""),
            "/api/states/binary_sensor.synthetic_missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => JsonResponse("[]")
        });
        var source = CreateReadingsSource(handler, new FixedTimeProvider(now), [], new()
        {
            ["Energy:CoolingAdviceInputs:0"] = "sensor.synthetic_indoor",
            ["Energy:CoolingAdviceInputs:1"] = "binary_sensor.synthetic_forecast",
            ["Energy:CoolingAdviceInputs:2"] = "binary_sensor.synthetic_missing"
        });

        var weather = (WeatherAreaData)await source.ReadAreaAsync(EnergyArea.Weather, CancellationToken.None);

        Assert.Equal(
            [new AdviceInput("Indoor", "22.4", "°C"), new AdviceInput("Forecast", null, null),
             new AdviceInput("binary_sensor.synthetic_missing", null, null)],
            weather.CoolingAdviceInputs);
        Assert.DoesNotContain("not returned", JsonSerializer.Serialize(weather));
    }

    [Fact]
    public async Task Temperature_history_retains_negative_values_and_missing_gaps_and_is_cached_for_five_minutes()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var historyCalls = 0;
        var handler = new CallbackHandler((request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.StartsWith("/api/history/", StringComparison.Ordinal))
            {
                return JsonResponse("""{"state":"-2","attributes":{"unit_of_measurement":"°C"}}""");
            }

            historyCalls++;
            Assert.Contains("filter_entity_id=sensor.synthetic_temperature", Uri.UnescapeDataString(request.RequestUri.Query));
            return JsonResponse("""
                [[
                  {"entity_id":"sensor.synthetic_temperature","state":"-5","attributes":{"unit_of_measurement":"°C"},"last_updated":"2026-12-02T10:00:00Z"},
                  {"entity_id":"sensor.synthetic_temperature","state":"unavailable","last_updated":"2026-12-03T09:00:00Z"},
                  {"entity_id":"sensor.synthetic_temperature","state":"-2","attributes":{"unit_of_measurement":"°C"},"last_updated":"2026-12-03T09:30:00Z"}
                ]]
                """);
        });
        var clock = new FixedTimeProvider(now);
        var source = CreateReadingsSource(handler, clock, new() { ["OutsideTemperature"] = "sensor.synthetic_temperature" });

        var weather = (WeatherAreaData)await source.ReadAreaAsync(EnergyArea.Weather, CancellationToken.None);
        Assert.Equal(-5m, weather.TemperatureHistory[0].Value);
        Assert.Null(weather.TemperatureHistory[1].Value);
        Assert.Equal(new MeasurementSample(now, -2m), weather.TemperatureHistory[^1]);
        Assert.False(weather.TemperatureHistoryUnavailable);

        clock.Now = now.AddMinutes(4);
        await source.ReadAreaAsync(EnergyArea.Weather, CancellationToken.None);
        Assert.Equal(1, historyCalls);
        clock.Now = now.AddMinutes(5);
        await source.ReadAreaAsync(EnergyArea.Weather, CancellationToken.None);
        Assert.Equal(2, historyCalls);
    }

    [Theory]
    [InlineData("heat_cool", "heating", 1)]
    [InlineData("heat_cool", "idle", 0)]
    [InlineData("off", "off", 0)]
    [InlineData("heat_cool", null, null)]
    [InlineData("unavailable", "heating", null)]
    public async Task Vehicle_climate_uses_actual_action_not_configured_mode(string state, string? action, int? expected)
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var handler = new CallbackHandler((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/api/states/climate.synthetic_car" => JsonResponse(JsonSerializer.Serialize(new
            {
                state,
                attributes = new { hvac_action = action, unrelated = "private-unrelated-value" }
            })),
            "/api/states/sensor.synthetic_range" => JsonResponse("""{"state":"250","attributes":{"unit_of_measurement":"km"}}"""),
            _ => JsonResponse("""{"state":"0","attributes":{"unit_of_measurement":"W"}}""")
        });
        var source = CreateReadingsSource(handler, new FixedTimeProvider(now), new()
        {
            ["VehicleChargingPower"] = "sensor.synthetic_charging",
            ["VehicleRange"] = "sensor.synthetic_range",
            ["VehicleClimateActive"] = "climate.synthetic_car"
        });

        var vehicle = (VehicleAreaData)await source.ReadAreaAsync(EnergyArea.Vehicle, CancellationToken.None);

        Assert.Equal(expected is { } value ? (decimal?)value : null, vehicle.ClimateActive?.Value);
        Assert.Equal(250m, vehicle.Range?.Value);
        Assert.Equal(MeasurementUnit.Kilometer, vehicle.Range?.Unit);
        Assert.Equal(0m, vehicle.ChargingPower.Value);
        Assert.DoesNotContain("private-unrelated-value", JsonSerializer.Serialize(vehicle));
    }

    [Theory]
    [InlineData(75, false)]
    [InlineData(101, true)]
    public async Task Battery_history_validates_percentages_without_hiding_current_battery(int historicalPercentage, bool unavailable)
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var handler = new CallbackHandler((request, _) =>
            request.RequestUri!.AbsolutePath.StartsWith("/api/history/", StringComparison.Ordinal)
                ? JsonResponse($$"""
                    [[{"entity_id":"sensor.synthetic_battery","state":"{{historicalPercentage}}","attributes":{"unit_of_measurement":"%"},"last_updated":"2026-12-02T10:00:00Z"}]]
                    """)
                : JsonResponse("""{"state":"67","attributes":{"unit_of_measurement":"%"}}"""));
        var source = CreateReadingsSource(handler, new FixedTimeProvider(now),
            new() { ["VehicleBatteryPercentage"] = "sensor.synthetic_battery" });

        var vehicle = (VehicleAreaData)await source.ReadAreaAsync(EnergyArea.Vehicle, CancellationToken.None);

        Assert.Equal(67m, vehicle.BatteryPercentage.Value);
        Assert.Equal(unavailable, vehicle.BatteryHistoryUnavailable);
        if (unavailable)
        {
            Assert.Empty(vehicle.BatteryHistory);
        }
        else
        {
            Assert.Equal(new MeasurementSample(now.AddHours(-24), historicalPercentage), vehicle.BatteryHistory[0]);
            Assert.Equal(new MeasurementSample(now, historicalPercentage), vehicle.BatteryHistory[^1]);
        }
    }

    private static HomeAssistantEnergyDataSource CreateReadingsSource(
        CallbackHandler handler, FixedTimeProvider clock, Dictionary<string, string> mappings,
        Dictionary<string, string?>? extraSettings = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "true"
        };
        foreach (var mapping in mappings)
        {
            settings[$"Energy:EntityMappings:{mapping.Key}"] = mapping.Value;
        }

        foreach (var setting in extraSettings ?? [])
        {
            settings[setting.Key] = setting.Value;
        }

        var runtime = CreateRuntime(settings);
        return new HomeAssistantEnergyDataSource(
            new HomeAssistantEntityClient(new HttpClient(handler), runtime, clock), runtime, clock);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class CallbackHandler(
        Func<HttpRequestMessage, int, HttpResponseMessage> callback) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(callback(request, Calls));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
