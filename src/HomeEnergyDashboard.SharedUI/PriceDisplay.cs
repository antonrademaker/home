using System.Globalization;
using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.SharedUI;

internal static class PriceColorScale
{
    public const decimal DefaultExpensiveCutoff = 1.25m;
    public const string NegativeColor = "#58a6ff";

    private const string PurpleColor = "#9055d6";
    private static readonly ColorStop[] FixedStops =
    [
        new(0m, "#53c77a"),
        new(0.20m, "#31c4b8"),
        new(0.30m, "#efc84a"),
        new(0.50m, "#f28c28"),
        new(0.75m, "#ef6b63"),
        new(1.00m, "#d64c93")
    ];

    public static string ColorForPrice(decimal value, decimal expensiveCutoff)
    {
        ValidateCutoff(expensiveCutoff);
        if (value < 0)
        {
            return NegativeColor;
        }

        if (value >= expensiveCutoff)
        {
            return PurpleColor;
        }

        var stops = GetStops(expensiveCutoff);
        var upperIndex = Array.FindIndex(stops, stop => stop.Value >= value);
        if (upperIndex <= 0)
        {
            return stops[0].Color;
        }

        var lower = stops[upperIndex - 1];
        var upper = stops[upperIndex];
        var position = (value - lower.Value) / (upper.Value - lower.Value);
        return Interpolate(lower.Color, upper.Color, position);
    }

    private static ColorStop[] GetStops(decimal expensiveCutoff) =>
        [.. FixedStops, new ColorStop(expensiveCutoff, PurpleColor)];

    private static string Interpolate(string lowerColor, string upperColor, decimal position)
    {
        var red = InterpolateChannel(lowerColor, upperColor, 1, position);
        var green = InterpolateChannel(lowerColor, upperColor, 3, position);
        var blue = InterpolateChannel(lowerColor, upperColor, 5, position);
        return $"#{red:x2}{green:x2}{blue:x2}";
    }

    private static int InterpolateChannel(string lowerColor, string upperColor, int offset, decimal position)
    {
        var lower = Convert.ToInt32(lowerColor.Substring(offset, 2), 16);
        var upper = Convert.ToInt32(upperColor.Substring(offset, 2), 16);
        return decimal.ToInt32(decimal.Round(lower + (upper - lower) * position, 0, MidpointRounding.AwayFromZero));
    }

    private static void ValidateCutoff(decimal expensiveCutoff)
    {
        if (expensiveCutoff <= FixedStops[^1].Value)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expensiveCutoff),
                "The expensive price cutoff must be greater than 1.00.");
        }
    }

    private sealed record ColorStop(decimal Value, string Color);
}

internal static class PriceFormatting
{
    public static bool IsAvailable(PriceInterval interval) =>
        interval.ValuePerKilowattHour is not null &&
        interval.Availability != MeasurementAvailability.Unavailable;

    public static string FormatPerKilowattHour(PriceInterval? interval, string locale, string unavailable)
    {
        if (interval?.ValuePerKilowattHour is not { } value)
        {
            return unavailable;
        }

        return $"{FormatCurrencyAmount(value, interval.Currency, locale, 3)}/kWh";
    }

    public static string FormatCurrencyAmount(decimal value, string currency, string locale, int decimalPlaces) =>
        value.ToString($"C{decimalPlaces}", GetCurrencyCulture(currency, locale));

    public static string CurrencySymbol(string currency) => currency.ToUpperInvariant() switch
    {
        "EUR" => "€",
        "USD" => "US$",
        "GBP" => "£",
        "CAD" => "CA$",
        "AUD" => "AU$",
        "JPY" => "¥",
        _ => currency.ToUpperInvariant()
    };

    private static CultureInfo GetCurrencyCulture(string currency, string locale)
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo(locale).Clone();
        culture.NumberFormat.CurrencySymbol = CurrencySymbol(currency);
        return culture;
    }
}
