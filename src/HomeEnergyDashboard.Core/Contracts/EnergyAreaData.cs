namespace HomeEnergyDashboard.Core.Contracts;

public abstract record EnergyAreaData(EnergyArea Area);

public sealed record PriceAreaData(
    IReadOnlyList<PriceInterval> Intervals,
    DateTimeOffset ExpectedThroughUtc,
    DateTimeOffset? PublishedThroughUtc) : EnergyAreaData(EnergyArea.Prices);

public sealed record SolarAreaData(
    Measurement ProductionPower,
    IReadOnlyList<Forecast> Forecasts) : EnergyAreaData(EnergyArea.Solar)
{
    public IReadOnlyList<PowerSample> PowerHistory { get; init; } = [];
    public bool PowerHistoryUnavailable { get; init; }
    public decimal? RemainingTodayKilowattHours { get; init; }
    public decimal? TomorrowKilowattHours { get; init; }
    public IReadOnlyList<SolarWeatherHour> Weather { get; init; } = [];
    public ForecastAttribution? WeatherAttribution { get; init; }
    public ForecastAttribution? CloudAttribution { get; init; }
    public IReadOnlyList<SolarEnergyHour> ActualEnergy { get; init; } = [];
    public IReadOnlyList<SolarForecastSnapshot> Baselines { get; init; } = [];
    public IReadOnlyList<string> Issues { get; init; } = [];
    public DateTimeOffset? ForecastRetrievedAtUtc { get; init; }
}

public sealed record ForecastAttribution(string Name, Uri Url, Uri LicenseUrl);

public sealed record GridAreaData(
    Measurement ImportPower,
    Measurement ExportPower) : EnergyAreaData(EnergyArea.Grid)
{
    // Signed net power from one sensor (positive = import, negative = export); null when not mapped.
    public Measurement? NetPower { get; init; }
    public IReadOnlyList<PowerSample> NetPowerHistory { get; init; } = [];
    public IReadOnlyList<ExportCompensationInterval> ExportCompensation { get; init; } = [];
    public bool PowerHistoryUnavailable { get; init; }
    public bool EnergyTodayConfigured { get; init; }
    public bool EnergyTodayUnavailable { get; init; }
    public DateTimeOffset? EnergyTodayObservedThroughUtc { get; init; }
    public IReadOnlyList<EnergyUsageHour> EnergyToday { get; init; } = [];
}

public sealed record ExportCompensationInterval(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    decimal EurosPerKilowattHour);

public sealed record EnergyUsageHour(
    DateTimeOffset StartUtc,
    decimal ImportedKilowattHours,
    decimal ExportedKilowattHours,
    decimal? SolarKilowattHours)
{
    public decimal? SolarUsedKilowattHours => SolarKilowattHours is { } solar
        ? Math.Max(0m, solar - ExportedKilowattHours) : null;
}

public sealed record VehicleAreaData(
    Measurement ChargingPower,
    Measurement BatteryPercentage) : EnergyAreaData(EnergyArea.Vehicle)
{
    public Measurement? Range { get; init; }
    public Measurement? ClimateActive { get; init; }
    public IReadOnlyList<MeasurementSample> BatteryHistory { get; init; } = [];
    public bool BatteryHistoryUnavailable { get; init; }
}

public sealed record WeatherAreaData(
    Measurement OutsideTemperature,
    Measurement RainRate,
    Measurement OpenWindowsForCooling) : EnergyAreaData(EnergyArea.Weather)
{
    public IReadOnlyList<MeasurementSample> TemperatureHistory { get; init; } = [];
    public IReadOnlyList<MeasurementSample> RainHistory { get; init; } = [];
    public bool TemperatureHistoryUnavailable { get; init; }
    public bool RainHistoryUnavailable { get; init; }
    public IReadOnlyList<AdviceInput> CoolingAdviceInputs { get; init; } = [];
}

public sealed record AdviceInput(string Label, string? State, string? Unit);

public sealed record AreaSnapshot<T>(
    T? Data,
    AreaAvailability Availability,
    DateTimeOffset? RetrievedAtUtc,
    string? DiagnosticCode = null);

public sealed record DashboardSnapshot(
    AreaSnapshot<PriceAreaData> Prices,
    AreaSnapshot<SolarAreaData> Solar,
    AreaSnapshot<GridAreaData> Grid,
    AreaSnapshot<VehicleAreaData> Vehicle)
{
    public AreaSnapshot<WeatherAreaData> Weather { get; init; } = new(null, AreaAvailability.Loading, null);
}
