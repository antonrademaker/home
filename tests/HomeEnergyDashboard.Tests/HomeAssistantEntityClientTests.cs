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
            if (historyCalls == 1)
            {
                Assert.Equal(now.AddHours(-1), start);
                Assert.DoesNotContain("skip_initial_state", request.RequestUri.Query);
                return JsonResponse(JsonSerializer.Serialize(new[]
                {
                    new[] { State("sensor.synthetic_import", start, "0", "W") }
                        .Concat(Enumerable.Range(0, 20).Select(index => State("sensor.synthetic_import", now.AddMinutes(index - 20),
                            index == 17 ? "unavailable" : index >= 18 ? "0" : "0.5", "kW"))).ToArray(),
                    new[]
                    {
                        State("sensor.synthetic_export", start, "0", "W"),
                        State("sensor.synthetic_export", now.AddMinutes(-2), "0.25", "kW"),
                        State("sensor.synthetic_export", now.AddMinutes(-1), "0.15", "kW")
                    }
                }));
            }

            Assert.Equal(now.AddMinutes(-16), start);
            Assert.Contains("skip_initial_state", request.RequestUri.Query);
            return JsonResponse(JsonSerializer.Serialize(new[]
            {
                new[]
                {
                    State("sensor.synthetic_import", now.AddSeconds(-30), "0", "W"),
                    State("sensor.synthetic_import", now.AddSeconds(30), "600", "W")
                },
                new[]
                {
                    State("sensor.synthetic_export", now.AddSeconds(-30), "300", "W"),
                    State("sensor.synthetic_export", now.AddSeconds(30), "0", "W")
                }
            }));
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
        Assert.Equal(15, first.NetPowerHistory.Count);
        Assert.Equal(now.AddMinutes(-15), first.NetPowerHistory[0].TimestampUtc);
        Assert.Null(first.NetPowerHistory[^3].Watts);
        Assert.Equal(-250m, first.NetPowerHistory[^2].Watts);
        Assert.Equal(-150m, first.NetPowerHistory[^1].Watts);
        Assert.DoesNotContain("not returned", JsonSerializer.Serialize(first));
        Assert.DoesNotContain("synthetic-test-token", JsonSerializer.Serialize(first));
        Assert.Equal(1, historyCalls);

        clock.Now = now.AddMinutes(1);
        var next = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);
        Assert.Equal(15, next.NetPowerHistory.Count);
        Assert.Equal(now.AddSeconds(30), next.NetPowerHistory[^1].TimestampUtc);
        Assert.Equal(600m, next.NetPowerHistory[^1].Watts);
        Assert.Equal(-300m, next.NetPowerHistory[^2].Watts);
        Assert.Equal(2, historyCalls);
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
