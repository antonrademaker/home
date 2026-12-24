using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.SharedUI;

public sealed record ReadingDisplayValue(
    decimal Value,
    MeasurementUnit Unit,
    MeasurementAvailability Availability,
    bool ShowSign = false,
    DateTimeOffset? RetrievedAtUtc = null);

internal sealed record HistoryStroke(string Path, string? Color = null)
{
    public string? Style => Color is null ? null : $"stroke: {Color}";

    public static IReadOnlyList<HistoryStroke> Build(
        IReadOnlyList<MeasurementSample> samples,
        Func<int, decimal> x,
        Func<decimal, decimal> y,
        bool stepped,
        Func<DateTimeOffset, decimal, string>? color,
        IReadOnlyList<DateTimeOffset> colorBoundaries)
    {
        if (color is null)
        {
            var commands = new List<string>();
            var connected = false;
            for (var index = 0; index < samples.Count; index++)
            {
                if (samples[index].Value is not { } value)
                {
                    connected = false;
                    continue;
                }

                commands.Add(!connected ? $"M{Point(x(index), y(value))}" :
                    stepped ? $"H{Number(x(index))} V{Number(y(value))}" : $"L{Point(x(index), y(value))}");
                connected = true;
            }

            return [new HistoryStroke(string.Join(' ', commands))];
        }

        var commandsByColor = new Dictionary<string, List<string>>();
        for (var index = 1; index < samples.Count; index++)
        {
            var left = samples[index - 1];
            var right = samples[index];
            if (left.Value is not { } from || right.Value is not { } to)
            {
                continue;
            }

            var duration = right.TimestampUtc - left.TimestampUtc;
            var cuts = new SortedSet<decimal> { 0m, 1m };
            if (from < 0 || to < 0)
            {
                if (from < 0 && to > 0 || from > 0 && to < 0)
                {
                    cuts.Add(-from / (to - from));
                }

                foreach (var boundary in colorBoundaries)
                {
                    if (boundary > left.TimestampUtc && boundary < right.TimestampUtc)
                    {
                        cuts.Add((boundary - left.TimestampUtc).Ticks / (decimal)duration.Ticks);
                    }
                }
            }

            var start = 0m;
            foreach (var end in cuts.Skip(1))
            {
                var middle = (start + end) / 2m;
                var timestamp = left.TimestampUtc.AddTicks((long)(duration.Ticks * middle));
                var stroke = color(timestamp, Interpolate(from, to, middle));
                if (!commandsByColor.TryGetValue(stroke, out var commands))
                {
                    commandsByColor.Add(stroke, commands = []);
                }

                var x0 = x(index - 1);
                var x1 = x(index);
                commands.Add($"M{Point(Interpolate(x0, x1, start), y(Interpolate(from, to, start)))} " +
                             $"L{Point(Interpolate(x0, x1, end), y(Interpolate(from, to, end)))}");
                start = end;
            }
        }

        return commandsByColor.Select(entry => new HistoryStroke(string.Join(' ', entry.Value), entry.Key)).ToArray();
    }

    private const int CoordinateDigits = 2;

    private static decimal Interpolate(decimal from, decimal to, decimal fraction) => from + (to - from) * fraction;
    private static string Point(decimal x, decimal y) => $"{Number(x)},{Number(y)}";
    private static string Number(decimal value) => SvgNumber.Format(value, CoordinateDigits);
}
