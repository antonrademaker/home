using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.Tests;

public sealed class SolarComparisonTests
{
    [Theory]
    [InlineData("2026-03-29", 23, "Europe/Berlin")]
    [InlineData("2026-10-25", 25, "Europe/Berlin")]
    [InlineData("2026-03-08", 23, "Synthetic/Midnight")]
    [InlineData("2026-11-01", 25, "Synthetic/Midnight")]
    public void Comparisons_require_the_actual_local_day_including_daylight_saving_hours(
        string dateText, int hourCount, string timeZone)
    {
        var date = DateOnly.Parse(dateText);
        var zone = timeZone == "Synthetic/Midnight"
            ? CreateMidnightTransitionZone() : TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var start = SolarComparisonBuilder.LocalMidnight(date, zone);
        var end = SolarComparisonBuilder.LocalMidnight(date.AddDays(1), zone);
        Assert.Equal(TimeSpan.FromHours(hourCount), end - start);
        var snapshot = new SolarForecastSnapshot(date, start.AddHours(-4),
            [new Forecast(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, 1m,
                MeasurementUnit.KilowattHour, start.AddHours(10), start.AddHours(11), "Synthetic", null, start.AddHours(-4))]);
        var actual = Enumerable.Range(0, hourCount)
            .Select(hour => new SolarEnergyHour(start.AddHours(hour), start.AddHours(hour + 1), 0m)).ToArray();
        var data = new SolarAreaData(
            new Measurement(EnergyRole.SolarProductionPower, 0m, MeasurementUnit.Watt,
                MeasurementAvailability.Available, "Synthetic", end, end), [])
        {
            ActualEnergy = actual,
            Baselines = [snapshot]
        };

        var complete = Assert.Single(SolarComparisonBuilder.Build(data, end, zone));
        Assert.Equal(0m, complete.ActualKilowattHours);
        Assert.Equal(-1m, complete.ErrorKilowattHours);
        var missing = Assert.Single(SolarComparisonBuilder.Build(
            data with { ActualEnergy = actual.Skip(1).ToArray() }, end, zone));
        Assert.Null(missing.ActualKilowattHours);
        Assert.Null(missing.ErrorKilowattHours);
        Assert.Empty(SolarComparisonBuilder.Build(data, end.AddMinutes(-1), zone));
    }

    private static TimeZoneInfo CreateMidnightTransitionZone()
    {
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 3, 2, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 11, 1, DayOfWeek.Sunday));
        return TimeZoneInfo.CreateCustomTimeZone(
            "Synthetic/Midnight", TimeSpan.FromHours(-5), "Synthetic", "Synthetic", "Synthetic daylight", [rule]);
    }
}
