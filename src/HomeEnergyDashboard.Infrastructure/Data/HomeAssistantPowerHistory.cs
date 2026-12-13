using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed partial class HomeAssistantEnergyDataSource
{
    private readonly ConcurrentDictionary<EnergyArea, PowerHistoryCache> _powerHistories = new();

    private async Task<GridAreaData> ReadGridAreaAsync(
        EnergyRuntimeOptions options, CancellationToken cancellationToken)
    {
        var import = await ReadMeasurementAsync(options, EnergyRole.GridImportPower, MeasurementUnit.Watt, cancellationToken);
        var export = await ReadMeasurementAsync(options, EnergyRole.GridExportPower, MeasurementUnit.Watt, cancellationToken);
        // A native net sensor avoids aligning separately updated import and export sensors; never mix both sources.
        var netMapped = configuration.TryGetEntityId(options, EnergyRole.GridNetPower, out _);
        var net = netMapped
            ? await ReadMeasurementAsync(options, EnergyRole.GridNetPower, MeasurementUnit.Watt, cancellationToken)
            : null;
        EnergyRole[] historyRoles = netMapped
            ? [EnergyRole.GridNetPower]
            : [EnergyRole.GridImportPower, EnergyRole.GridExportPower];
        var history = await ReadPowerHistoryPartAsync(options, EnergyArea.Grid, historyRoles, cancellationToken);
        return await WithEnergyTodayAsync(new GridAreaData(import, export)
        {
            NetPower = net,
            NetPowerHistory = history ?? [],
            PowerHistoryUnavailable = history is null
        }, options, cancellationToken);
    }

    private static SolarAreaData WithPowerHistory(SolarAreaData solar, PowerSample[]? history) => solar with
    {
        PowerHistory = history ?? [],
        PowerHistoryUnavailable = history is null
    };

    private async Task<PowerSample[]?> ReadPowerHistoryPartAsync(
        EnergyRuntimeOptions options, EnergyArea area, EnergyRole[] roles, CancellationToken cancellationToken)
    {
        try
        {
            var mappings = roles.ToDictionary(role => role, role =>
                configuration.TryGetEntityId(options, role, out var id)
                    ? id : throw new EnergyDataUnavailableException("power-history-entity-mapping-missing"));
            var settings = JsonSerializer.Serialize(new { options.HomeAssistant, mappings });
            var now = timeProvider.GetUtcNow();
            if (_powerHistories.TryGetValue(area, out var previous) &&
                previous.Configuration == settings && previous.RetrievedAtUtc == now)
            {
                return previous.Samples;
            }

            var firstMinute = PowerHistoryBuckets.FirstMinute(now);
            // Recorder's initial state seeds the value held at the window start; later states hold until the next change.
            var start = firstMinute.AddTicks(-10);
            var response = await entityClient.ReadHistoryAsync(mappings.Values.ToArray(), start, now, true, cancellationToken);
            var samples = ParsePowerHistory(response, mappings, start, now);
            var readings = area != EnergyArea.Grid
                ? samples[EnergyRole.SolarProductionPower].Select(sample => new PowerSample(sample.TimestampUtc, sample.Watts))
                : samples.TryGetValue(EnergyRole.GridNetPower, out var netSamples)
                    ? netSamples.Select(sample => new PowerSample(sample.TimestampUtc, sample.Watts))
                    : NetPowerHistory(samples);
            var buckets = PowerHistoryBuckets.Average(firstMinute, now, readings.ToArray());

            _powerHistories[area] = new PowerHistoryCache(settings, now, buckets);
            return buckets;
        }
        catch (EnergyDataUnavailableException exception)
        {
            logger?.LogWarning("Power history for {Area} unavailable ({DiagnosticCode}).", area, exception.DiagnosticCode);
        }
        catch (HttpRequestException)
        {
            logger?.LogWarning("Power history request for {Area} failed.", area);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("Power history request for {Area} timed out.", area);
        }

        return null;
    }

    private static Dictionary<EnergyRole, HistoricalPower[]> ParsePowerHistory(
        JsonElement response, Dictionary<EnergyRole, string> mappings, DateTimeOffset start, DateTimeOffset end)
    {
        var samples = mappings.Keys.ToDictionary(role => role, _ => new List<HistoricalPower>());
        foreach (var series in response.EnumerateArray())
        {
            if (series.ValueKind != JsonValueKind.Array)
            {
                throw new EnergyDataUnavailableException("invalid-power-history");
            }

            foreach (var state in series.EnumerateArray())
            {
                if (state.ValueKind != JsonValueKind.Object ||
                    !state.TryGetProperty("entity_id", out var entity) || entity.ValueKind != JsonValueKind.String)
                {
                    throw new EnergyDataUnavailableException("invalid-power-history");
                }

                var mapping = mappings.FirstOrDefault(pair => pair.Value == entity.GetString());
                if (mapping.Value is null)
                {
                    throw new EnergyDataUnavailableException("unexpected-power-history-entity");
                }

                if (!state.TryGetProperty("last_updated", out var updated) || !TryParseExplicitOffset(updated, out var timestamp) ||
                    timestamp < start || timestamp > end ||
                    !state.TryGetProperty("state", out var value) || value.ValueKind != JsonValueKind.String)
                {
                    throw new EnergyDataUnavailableException("invalid-power-history");
                }

                decimal? watts = null;
                if (decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    if (!state.TryGetProperty("attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Object ||
                        !attributes.TryGetProperty("unit_of_measurement", out var unit) || unit.ValueKind != JsonValueKind.String ||
                        !TryNormalizeUnit(mapping.Key, unit.GetString(), number, out var normalized) ||
                        normalized < 0 && mapping.Key != EnergyRole.GridNetPower)
                    {
                        throw new EnergyDataUnavailableException("unsupported-power-history-unit-or-value");
                    }

                    watts = normalized;
                }
                else if (value.GetString() is not ("unknown" or "unavailable"))
                {
                    throw new EnergyDataUnavailableException("invalid-power-history-value");
                }

                samples[mapping.Key].Add(new HistoricalPower(timestamp, watts));
            }
        }

        return samples.ToDictionary(pair => pair.Key, pair => pair.Value
            .GroupBy(sample => sample.TimestampUtc).Select(group => group.Last())
            .OrderBy(sample => sample.TimestampUtc).ToArray());
    }

    private static IEnumerable<PowerSample> NetPowerHistory(Dictionary<EnergyRole, HistoricalPower[]> samples)
    {
        var events = samples[EnergyRole.GridImportPower].Select(sample => (Role: EnergyRole.GridImportPower, Sample: sample))
            .Concat(samples[EnergyRole.GridExportPower].Select(sample => (Role: EnergyRole.GridExportPower, Sample: sample)))
            .GroupBy(item => item.Sample.TimestampUtc).OrderBy(group => group.Key);
        decimal? import = null;
        decimal? export = null;
        foreach (var group in events)
        {
            foreach (var item in group)
            {
                if (item.Role == EnergyRole.GridImportPower)
                {
                    import = item.Sample.Watts;
                }
                else
                {
                    export = item.Sample.Watts;
                }
            }

            // Net power is unknown until both sides are known and whenever either side becomes unknown.
            yield return new PowerSample(group.Key, import - export);
        }
    }

    private sealed record HistoricalPower(DateTimeOffset TimestampUtc, decimal? Watts);
    private sealed record PowerHistoryCache(string Configuration, DateTimeOffset RetrievedAtUtc, PowerSample[] Samples);
}

internal static class PowerHistoryBuckets
{
    private const int Count = 60;

    public static DateTimeOffset FirstMinute(DateTimeOffset now) =>
        new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero).AddMinutes(1 - Count);

    public static PowerSample[] Create(DateTimeOffset firstMinute) =>
        Enumerable.Range(0, Count).Select(index => new PowerSample(firstMinute.AddMinutes(index), 0m)).ToArray();

    // Each ordered reading holds until the next one (or now); minutes average only over time with a known value.
    public static PowerSample[] Average(DateTimeOffset firstMinute, DateTimeOffset now, PowerSample[] readings)
    {
        var origin = firstMinute.UtcTicks;
        var sums = new decimal[Count];
        var known = new long[Count];
        for (var i = 0; i < readings.Length; i++)
        {
            if (readings[i].Watts is not { } watts)
            {
                continue;
            }

            var from = Math.Max(readings[i].TimestampUtc.UtcTicks, origin);
            var to = Math.Min(i + 1 < readings.Length ? readings[i + 1].TimestampUtc.UtcTicks : now.UtcTicks, now.UtcTicks);
            while (from < to)
            {
                var index = (int)((from - origin) / TimeSpan.TicksPerMinute);
                var end = Math.Min(to, origin + (index + 1) * TimeSpan.TicksPerMinute);
                sums[index] += watts * (end - from);
                known[index] += end - from;
                from = end;
            }
        }

        return Enumerable.Range(0, Count).Select(index => new PowerSample(firstMinute.AddMinutes(index),
            known[index] == 0 ? null : Math.Round(sums[index] / known[index], 2))).ToArray();
    }
}
