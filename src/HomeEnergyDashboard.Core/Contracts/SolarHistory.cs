using HomeEnergyDashboard.Core.Time;

namespace HomeEnergyDashboard.Core.Contracts;

public sealed record SolarEnergyHour(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    decimal KilowattHours);

public sealed record SolarWeatherHour(
    DateTimeOffset StartUtc,
    decimal? TemperatureCelsius,
    string? Condition,
    decimal? CloudCoveragePercent);

public sealed record SolarForecastSnapshot(
    DateOnly TargetDate,
    DateTimeOffset CapturedAtUtc,
    IReadOnlyList<Forecast> Hours);

public sealed record SolarDailyComparison(
    DateOnly Date,
    DateTimeOffset CapturedAtUtc,
    decimal ForecastKilowattHours,
    decimal? ActualKilowattHours)
{
    public decimal? ErrorKilowattHours => ActualKilowattHours - ForecastKilowattHours;
    public decimal? ErrorPercent => ForecastKilowattHours > 0
        ? ErrorKilowattHours / ForecastKilowattHours * 100
        : null;
}

public static class SolarComparisonBuilder
{
    public static IReadOnlyList<SolarDailyComparison> Build(
        SolarAreaData data,
        DateTimeOffset nowUtc,
        TimeZoneInfo timeZone)
    {
        var actual = data.ActualEnergy.ToDictionary(hour => hour.StartUtc);
        var comparisons = new List<SolarDailyComparison>();
        foreach (var snapshot in data.Baselines.OrderByDescending(item => item.TargetDate))
        {
            var start = LocalMidnight(snapshot.TargetDate, timeZone);
            var end = LocalMidnight(snapshot.TargetDate.AddDays(1), timeZone);
            if (end > nowUtc)
            {
                continue;
            }

            decimal? total = 0m;
            for (var hour = start; hour < end; hour = hour.AddHours(1))
            {
                if (!actual.TryGetValue(hour, out var reading) ||
                    reading.EndUtc != hour.AddHours(1))
                {
                    total = null;
                    break;
                }

                total += reading.KilowattHours;
            }

            comparisons.Add(new SolarDailyComparison(
                snapshot.TargetDate,
                snapshot.CapturedAtUtc,
                snapshot.Hours.Sum(hour => hour.Value),
                total));
        }

        return comparisons;
    }

    public static DateTimeOffset LocalMidnight(DateOnly date, TimeZoneInfo timeZone) =>
        LocalDay.StartUtc(date, timeZone);
}
