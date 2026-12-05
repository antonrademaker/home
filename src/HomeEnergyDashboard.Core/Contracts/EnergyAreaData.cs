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
    public string? WeatherAttribution { get; init; }
    public IReadOnlyList<SolarEnergyHour> ActualEnergy { get; init; } = [];
    public IReadOnlyList<SolarForecastSnapshot> Baselines { get; init; } = [];
    public IReadOnlyList<string> Issues { get; init; } = [];
    public DateTimeOffset? ForecastRetrievedAtUtc { get; init; }
}

public sealed record GridAreaData(
    Measurement ImportPower,
    Measurement ExportPower) : EnergyAreaData(EnergyArea.Grid)
{
    public IReadOnlyList<PowerSample> NetPowerHistory { get; init; } = [];
    public bool PowerHistoryUnavailable { get; init; }
}

public sealed record VehicleAreaData(
    Measurement ChargingPower,
    Measurement BatteryPercentage) : EnergyAreaData(EnergyArea.Vehicle);

public sealed record AreaSnapshot<T>(
    T? Data,
    AreaAvailability Availability,
    DateTimeOffset? RetrievedAtUtc,
    string? DiagnosticCode = null);

public sealed record DashboardSnapshot(
    AreaSnapshot<PriceAreaData> Prices,
    AreaSnapshot<SolarAreaData> Solar,
    AreaSnapshot<GridAreaData> Grid,
    AreaSnapshot<VehicleAreaData> Vehicle);
