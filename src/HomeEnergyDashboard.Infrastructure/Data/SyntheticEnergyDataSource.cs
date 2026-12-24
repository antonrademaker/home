using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed class SyntheticEnergyDataSource(
    EnergyRuntimeConfiguration configuration,
    TimeProvider timeProvider)
{
    public Task<EnergyAreaData> ReadAreaAsync(EnergyArea area, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = configuration.Read();
        var configurationError = configuration.ValidateStartup(options);
        if (configurationError is not null)
        {
            throw new EnergyDataUnavailableException("invalid-runtime-configuration");
        }

        if (!string.Equals(options.Mode, "Synthetic", StringComparison.OrdinalIgnoreCase))
        {
            throw new EnergyDataUnavailableException("synthetic-mode-not-selected");
        }

        if (!Enum.TryParse<SyntheticScenario>(options.Scenario, true, out var scenario))
        {
            throw new EnergyDataUnavailableException("unsupported-synthetic-scenario");
        }

        if (scenario == SyntheticScenario.Outage)
        {
            throw new EnergyDataUnavailableException("synthetic-upstream-outage");
        }

        var now = timeProvider.GetUtcNow();
        var retrievedAt = scenario == SyntheticScenario.Stale ? now.AddMinutes(-30) : now;
        var availability = scenario == SyntheticScenario.Stale
            ? MeasurementAvailability.Stale
            : MeasurementAvailability.Available;

        EnergyAreaData data = area switch
        {
            EnergyArea.Prices => CreatePrices(now, retrievedAt, availability, scenario),
            EnergyArea.Solar => CreateSolar(now, retrievedAt, availability, scenario),
            EnergyArea.Grid => scenario == SyntheticScenario.Exporting
                ? CreateExportingGrid(now)
                : CreateGrid(now, retrievedAt, availability, scenario),
            EnergyArea.Vehicle => CreateVehicle(retrievedAt, availability, scenario),
            EnergyArea.Weather => CreateWeather(retrievedAt, availability, scenario),
            _ => throw new ArgumentOutOfRangeException(nameof(area))
        };

        return Task.FromResult(data);
    }

    private static GridAreaData CreateExportingGrid(DateTimeOffset now)
    {
        var hour = new DateTimeOffset(now.UtcDateTime.Date.AddHours(now.Hour), TimeSpan.Zero);
        var history = PowerHistoryBuckets.Create(PowerHistoryBuckets.FirstMinute(now));
        for (var index = 0; index < history.Length; index++)
        {
            var sample = history[index];
            var minute = sample.TimestampUtc.Minute;
            history[index] = sample with { Watts = minute is >= 5 and < 10 ? 180m : -420m };
        }

        var current = history[^1].Watts.GetValueOrDefault();
        return new GridAreaData(
            Available(EnergyRole.GridImportPower, Math.Max(0m, current), MeasurementUnit.Watt, now, MeasurementAvailability.Available),
            Available(EnergyRole.GridExportPower, Math.Max(0m, -current), MeasurementUnit.Watt, now, MeasurementAvailability.Available))
        {
            NetPower = Available(EnergyRole.GridNetPower, current, MeasurementUnit.Watt, now, MeasurementAvailability.Available),
            NetPowerHistory = history,
            ExportCompensation = new[] { hour.AddHours(-1), hour }.SelectMany(start => new ExportCompensationInterval[]
            {
                new(start, start.AddMinutes(15), 0.12m),
                new(start.AddMinutes(15), start.AddMinutes(30), 0m),
                new(start.AddMinutes(30), start.AddMinutes(45), -0.02m)
            }).ToArray(),
            EnergyTodayConfigured = true,
            EnergyToday = CreateEnergyToday(now)
        };
    }

    private static PriceAreaData CreatePrices(
        DateTimeOffset now,
        DateTimeOffset retrievedAt,
        MeasurementAvailability availability,
        SyntheticScenario scenario)
    {
        var firstStart = new DateTimeOffset(now.UtcDateTime.Date.AddHours(now.Hour), TimeSpan.Zero);
        var intervals = new List<PriceInterval>();
        for (var index = 0; index < 25; index++)
        {
            var start = firstStart.AddHours(index);
            var end = start.AddHours(1);
            var price = 0.18m + (index % 5 * 0.015m);
            var intervalAvailability = availability;

            if (scenario == SyntheticScenario.NegativePrices && index == 2)
            {
                price = -0.035m;
            }

            if (scenario == SyntheticScenario.Missing && index == 3)
            {
                price = 0m;
                intervalAvailability = MeasurementAvailability.Unavailable;
            }

            intervals.Add(new PriceInterval(
                start,
                end,
                intervalAvailability == MeasurementAvailability.Unavailable ? null : price,
                "USD",
                PricingBasis.Wholesale,
                intervalAvailability,
                "Synthetic",
                retrievedAt,
                retrievedAt));
        }

        return new PriceAreaData(intervals, now.AddHours(24), intervals[^1].EndUtc);
    }

    private static SolarAreaData CreateSolar(
        DateTimeOffset now,
        DateTimeOffset retrievedAt,
        MeasurementAvailability availability,
        SyntheticScenario scenario)
    {
        var production = scenario == SyntheticScenario.Missing
            ? Unavailable(EnergyRole.SolarProductionPower, MeasurementUnit.Watt, retrievedAt)
            : Available(EnergyRole.SolarProductionPower, 1850m, MeasurementUnit.Watt, retrievedAt, availability);
        if (scenario == SyntheticScenario.Missing)
        {
            return new SolarAreaData(production, [])
            {
                PowerHistory = PowerHistoryBuckets.Create(PowerHistoryBuckets.FirstMinute(now))
            };
        }

        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        static decimal Energy(DateTimeOffset hour) =>
            decimal.Round((decimal)Math.Max(0, Math.Sin((hour.Hour - 6) * Math.PI / 12)) * 0.8m, 3);
        Forecast ForecastFor(DateTimeOffset hour, DateTimeOffset capturedAt) =>
            new(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, Energy(hour),
                MeasurementUnit.KilowattHour, hour, hour.AddHours(1), "Synthetic", capturedAt, capturedAt);
        var forecasts = Enumerable.Range(0, 48)
            .Select(hour => ForecastFor(today.AddHours(hour), retrievedAt)).ToArray();
        return new SolarAreaData(production, forecasts)
        {
            PowerHistory = CreatePowerHistory(now, retrievedAt, 1850m),
            RemainingTodayKilowattHours = forecasts
                .Where(hour => hour.PeriodEndUtc > now && hour.PeriodStartUtc < today.AddDays(1))
                .Sum(hour => hour.Value * (decimal)Math.Min(1, (hour.PeriodEndUtc - now).TotalHours)),
            TomorrowKilowattHours = forecasts.Where(hour => hour.PeriodStartUtc >= today.AddDays(1)).Sum(hour => hour.Value),
            Weather = forecasts.Select(hour => new SolarWeatherHour(
                hour.PeriodStartUtc, 8 + hour.PeriodStartUtc.Hour % 5,
                hour.PeriodStartUtc.Hour is >= 8 and < 18 ? "partlycloudy" : "clear-night", 30m)).ToArray(),
            ActualEnergy = Enumerable.Range(0, 24 * 5).Select(hour => today.AddDays(-3).AddHours(hour))
                .Where(hour => hour.AddHours(1) <= now)
                .Select(hour => new SolarEnergyHour(hour, hour.AddHours(1), Energy(hour) * 0.9m)).ToArray(),
            Baselines = Enumerable.Range(-3, 5).Select(day =>
            {
                var start = today.AddDays(day);
                var capture = start.AddDays(-1).AddHours(20);
                return new SolarForecastSnapshot(DateOnly.FromDateTime(start.Date), capture,
                    Enumerable.Range(0, 24).Select(hour => ForecastFor(start.AddHours(hour), capture)).ToArray());
            }).Where(snapshot => snapshot.CapturedAtUtc <= now).ToArray(),
            ForecastRetrievedAtUtc = retrievedAt
        };
    }

    private static GridAreaData CreateGrid(
        DateTimeOffset now,
        DateTimeOffset retrievedAt,
        MeasurementAvailability availability,
        SyntheticScenario scenario)
    {
        var import = scenario == SyntheticScenario.Missing
            ? Unavailable(EnergyRole.GridImportPower, MeasurementUnit.Watt, retrievedAt)
            : Available(EnergyRole.GridImportPower, 0m, MeasurementUnit.Watt, retrievedAt, availability);
        var export = Available(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt, retrievedAt, availability);

        return new GridAreaData(import, export)
        {
            NetPowerHistory = PowerHistoryBuckets.Create(PowerHistoryBuckets.FirstMinute(now)),
            EnergyTodayConfigured = true,
            EnergyTodayObservedThroughUtc = retrievedAt,
            EnergyTodayUnavailable = scenario == SyntheticScenario.Missing,
            EnergyToday = scenario == SyntheticScenario.Missing ? [] : CreateEnergyToday(retrievedAt)
        };
    }

    private static EnergyUsageHour[] CreateEnergyToday(DateTimeOffset retrievedAt)
    {
        var start = new DateTimeOffset(retrievedAt.UtcDateTime.Date, TimeSpan.Zero);
        return Enumerable.Range(0, Math.Max(0, retrievedAt.Hour))
            .Select(hour => new EnergyUsageHour(
                start.AddHours(hour),
                hour is >= 9 and <= 15 ? 0.1m : 0.35m,
                hour is >= 11 and <= 14 ? 0.4m : 0m,
                hour is >= 8 and <= 16 ? 0.9m - Math.Abs(12 - hour) * 0.15m : 0m))
            .ToArray();
    }

    private static VehicleAreaData CreateVehicle(
        DateTimeOffset retrievedAt,
        MeasurementAvailability availability,
        SyntheticScenario scenario)
    {
        if (scenario == SyntheticScenario.Missing)
        {
            return new VehicleAreaData(
                Unavailable(EnergyRole.VehicleChargingPower, MeasurementUnit.Watt, retrievedAt),
                Unavailable(EnergyRole.VehicleBatteryPercentage, MeasurementUnit.Percent, retrievedAt));
        }

        var chargingPower = scenario == SyntheticScenario.Charging ? 3600m : 0m;
        var batteryPercentage = scenario == SyntheticScenario.Charging ? 62m : 78m;
        return new VehicleAreaData(
            Available(EnergyRole.VehicleChargingPower, chargingPower, MeasurementUnit.Watt, retrievedAt, availability),
            Available(EnergyRole.VehicleBatteryPercentage, batteryPercentage, MeasurementUnit.Percent, retrievedAt, availability))
        {
            Range = Available(EnergyRole.VehicleRange, 280m, MeasurementUnit.Kilometer, retrievedAt, availability),
            ClimateActive = Available(EnergyRole.VehicleClimateActive,
                scenario == SyntheticScenario.Charging ? 1m : 0m, MeasurementUnit.State, retrievedAt, availability),
            BatteryHistory = Enumerable.Range(0, 97).Select(index => new MeasurementSample(
                retrievedAt.AddMinutes((index - 96) * 15),
                index < 60 ? 80m - index / 5 : batteryPercentage)).ToArray()
        };
    }

    private static WeatherAreaData CreateWeather(
        DateTimeOffset retrievedAt, MeasurementAvailability availability, SyntheticScenario scenario)
    {
        if (scenario == SyntheticScenario.Missing)
        {
            return new WeatherAreaData(
                Unavailable(EnergyRole.OutsideTemperature, MeasurementUnit.Celsius, retrievedAt),
                Unavailable(EnergyRole.RainRate, MeasurementUnit.MillimetersPerHour, retrievedAt),
                Unavailable(EnergyRole.OpenWindowsForCooling, MeasurementUnit.State, retrievedAt))
            {
                TemperatureHistoryUnavailable = true,
                RainHistoryUnavailable = true
            };
        }

        return new WeatherAreaData(
            Available(EnergyRole.OutsideTemperature, 12.5m, MeasurementUnit.Celsius, retrievedAt, availability),
            Available(EnergyRole.RainRate, 0m, MeasurementUnit.MillimetersPerHour, retrievedAt, availability),
            Available(EnergyRole.OpenWindowsForCooling, 1m, MeasurementUnit.State, retrievedAt, availability))
        {
            TemperatureHistory = Enumerable.Range(0, 97).Select(index => new MeasurementSample(
                retrievedAt.AddMinutes((index - 96) * 15),
                12.5m + (decimal)Math.Sin(index * Math.PI / 48) * 3m)).ToArray(),
            RainHistory = Enumerable.Range(0, 97).Select(index => new MeasurementSample(
                retrievedAt.AddMinutes((index - 96) * 15), index is > 30 and < 45 ? 0.6m : 0m)).ToArray(),
            CoolingAdviceInputs =
            [
                new AdviceInput("Indoor temperature", "22.4", "°C"),
                new AdviceInput("Outside temperature", "12.5", "°C"),
                new AdviceInput("Precipitation forecast", "off", null)
            ]
        };
    }

    private static Measurement Available(
        EnergyRole role,
        decimal value,
        MeasurementUnit unit,
        DateTimeOffset retrievedAt,
        MeasurementAvailability availability) =>
        new(role, value, unit, availability, "Synthetic", retrievedAt, retrievedAt);

    private static PowerSample[] CreatePowerHistory(DateTimeOffset now, DateTimeOffset retrievedAt, decimal current)
    {
        var buckets = PowerHistoryBuckets.Create(PowerHistoryBuckets.FirstMinute(now));
        for (var index = 0; index < buckets.Length && buckets[index].TimestampUtc <= retrievedAt; index++)
        {
            buckets[index] = buckets[index] with { Watts = current + (index % 5 - 4) * 80m };
        }

        return buckets;
    }

    private static Measurement Unavailable(EnergyRole role, MeasurementUnit unit, DateTimeOffset retrievedAt) =>
        new(role, null, unit, MeasurementAvailability.Unavailable, "Synthetic", retrievedAt, null);
}
