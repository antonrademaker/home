using System.Globalization;

namespace HomeEnergyDashboard.SharedUI;

// Invariant SVG attribute numbers; custom format strings round half away from zero.
internal static class SvgNumber
{
    public static string Format(decimal value, int fractionDigits) =>
        value.ToString(Pattern(fractionDigits), CultureInfo.InvariantCulture);

    public static string Format(double value, int fractionDigits) =>
        value.ToString(Pattern(fractionDigits), CultureInfo.InvariantCulture);

    private static string Pattern(int fractionDigits)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fractionDigits);
        return fractionDigits == 0 ? "0" : "0." + new string('#', fractionDigits);
    }
}
