using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using HomeEnergyDashboard.Infrastructure.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeEnergyDashboard.Tests;

public sealed class EnergyPollingServiceTests
{
    [Fact]
    public async Task Failed_price_poll_does_not_suppress_other_areas()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var configuration = new EnergyRuntimeConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Energy:Mode"] = "Synthetic",
                ["Energy:Scenario"] = "Normal",
                ["Energy:Polling:PricesSeconds"] = "3600",
                ["Energy:Polling:SolarSeconds"] = "3600",
                ["Energy:Polling:GridSeconds"] = "3600",
                ["Energy:Polling:VehicleSeconds"] = "3600"
            })
            .Build());
        var cache = new DashboardCache();
        var source = new PartialFailureSource(now);
        var poller = new EnergyPollingService(
            source,
            cache,
            configuration,
            new FixedTimeProvider(now),
            NullLogger<EnergyPollingService>.Instance);

        var cancellationToken = TestContext.Current.CancellationToken;
        await poller.StartAsync(cancellationToken);
        await source.AllAreasRequested.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        await poller.StopAsync(cancellationToken);
        var snapshot = cache.GetSnapshot();

        Assert.Equal(AreaAvailability.Unavailable, snapshot.Prices.Availability);
        Assert.Equal("price-source-unavailable", snapshot.Prices.DiagnosticCode);
        Assert.Equal(AreaAvailability.Available, snapshot.Solar.Availability);
        Assert.Equal(AreaAvailability.Available, snapshot.Grid.Availability);
        Assert.Equal(AreaAvailability.Available, snapshot.Vehicle.Availability);
        Assert.Equal(now, snapshot.Solar.RetrievedAtUtc);
        Assert.Equal(0m, snapshot.Grid.Data?.ImportPower.Value);
    }

    [Fact]
    public async Task Poll_telemetry_reports_bounded_outcomes_and_last_success_age()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
        var cache = new DashboardCache();
        var config = new EnergyRuntimeConfiguration(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Energy:Mode"] = "Synthetic",
                ["Energy:Polling:VehicleSeconds"] = "0"
            }).Build());
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var measurements = new ConcurrentQueue<(string Name, double Value, string[] Tags)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == EnergyTelemetry.Name)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            measurements.Enqueue((instrument.Name, value, FormatTags(tags))));
        meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            measurements.Enqueue((instrument.Name, value, FormatTags(tags))));
        meterListener.Start();
        static string[] FormatTags(ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            tags.ToArray().Select(tag => $"{tag.Key}={tag.Value}").ToArray();

        var spans = new ConcurrentQueue<Activity>();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var marker = new Activity("poll-test").Start();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == EnergyTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span =>
            {
                if (span.TraceId == marker.TraceId && span.DisplayName.StartsWith("poll ", StringComparison.Ordinal))
                {
                    spans.Enqueue(span);
                    if (spans.Count == 5)
                    {
                        finished.TrySetResult();
                    }
                }
            }
        };
        ActivitySource.AddActivityListener(activityListener);
        var telemetry = new EnergyTelemetry(services.GetRequiredService<IMeterFactory>(), cache, clock, _ => { });
        var synthetic = new SyntheticEnergyDataSource(config, clock);
        using var poller = new EnergyPollingService(new TelemetryTestSource(synthetic), cache, config, clock,
            NullLogger<EnergyPollingService>.Instance, telemetry);
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await poller.StartAsync(ct);
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            await poller.StopAsync(ct);
        }
        finally
        {
            marker.Stop();
        }

        var expected = new Dictionary<string, string>
        {
            ["prices"] = "failure", ["solar"] = "success", ["grid"] = "timeout",
            ["vehicle"] = "invalid-configuration", ["weather"] = "success"
        };
        Assert.Equal(expected.Count, spans.Count);
        Assert.All(spans, span => Assert.Equal(expected[(string)span.GetTagItem("energy.area")!], span.GetTagItem("outcome")));
        foreach (var pair in expected)
        {
            var tags = new[] { $"energy.area={pair.Key}", $"outcome={pair.Value}" };
            Assert.Contains(measurements, measurement => measurement.Name == "home_energy.poll.duration"
                && measurement.Value >= 0 && measurement.Tags.SequenceEqual(tags));
            Assert.Contains(measurements, measurement => measurement.Name == "home_energy.poll.count"
                && measurement.Value == 1 && measurement.Tags.SequenceEqual(tags));
        }

        cache.SetFailure(EnergyArea.Solar, "synthetic-outage");
        clock.Now = now.AddSeconds(42);
        meterListener.RecordObservableInstruments();
        var ages = measurements.Where(measurement => measurement.Name == "home_energy.data.age").ToArray();
        Assert.Equal(2, ages.Length);
        Assert.All(ages, age => Assert.Equal(42, age.Value));
        Assert.Contains(ages, age => age.Tags.SequenceEqual(["energy.area=solar"]));
        Assert.Contains(ages, age => age.Tags.SequenceEqual(["energy.area=weather"]));
    }

    private sealed class TelemetryTestSource(SyntheticEnergyDataSource synthetic) : IEnergyDataSource
    {
        public Task<EnergyAreaData> ReadAreaAsync(EnergyArea area, CancellationToken cancellationToken) => area switch
        {
            EnergyArea.Prices => Task.FromException<EnergyAreaData>(new EnergyDataUnavailableException("synthetic-outage")),
            EnergyArea.Grid => Task.FromException<EnergyAreaData>(new TaskCanceledException()),
            _ => synthetic.ReadAreaAsync(area, cancellationToken)
        };
    }

    private sealed class PartialFailureSource(DateTimeOffset now) : IEnergyDataSource
    {
        private readonly TaskCompletionSource _allAreasRequested = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requestedAreaCount;

        public Task AllAreasRequested => _allAreasRequested.Task;

        public Task<EnergyAreaData> ReadAreaAsync(EnergyArea area, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _requestedAreaCount) == Enum.GetValues<EnergyArea>().Length)
            {
                _allAreasRequested.TrySetResult();
            }

            return area switch
            {
                EnergyArea.Prices => Task.FromException<EnergyAreaData>(
                    new EnergyDataUnavailableException("price-source-unavailable")),
                EnergyArea.Solar => Task.FromResult<EnergyAreaData>(new SolarAreaData(
                    Measurement(EnergyRole.SolarProductionPower, 800m, MeasurementUnit.Watt),
                    [])),
                EnergyArea.Grid => Task.FromResult<EnergyAreaData>(new GridAreaData(
                    Measurement(EnergyRole.GridImportPower, 0m, MeasurementUnit.Watt),
                    Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt))),
                EnergyArea.Vehicle => Task.FromResult<EnergyAreaData>(new VehicleAreaData(
                    Measurement(EnergyRole.VehicleChargingPower, 0m, MeasurementUnit.Watt),
                    Measurement(EnergyRole.VehicleBatteryPercentage, 80m, MeasurementUnit.Percent))),
                EnergyArea.Weather => Task.FromResult<EnergyAreaData>(new WeatherAreaData(
                    Measurement(EnergyRole.OutsideTemperature, 10m, MeasurementUnit.Celsius),
                    Measurement(EnergyRole.RainRate, 0m, MeasurementUnit.MillimetersPerHour),
                    Measurement(EnergyRole.OpenWindowsForCooling, 0m, MeasurementUnit.State))),
                _ => throw new ArgumentOutOfRangeException(nameof(area), area, "Unknown energy area.")
            };
        }

        private Measurement Measurement(EnergyRole role, decimal value, MeasurementUnit unit) =>
            new(role, value, unit, MeasurementAvailability.Available, "Synthetic", now, now);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
