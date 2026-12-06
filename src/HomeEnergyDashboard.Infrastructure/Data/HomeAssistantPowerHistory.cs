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
        var history = await ReadPowerHistoryPartAsync(
            options, EnergyArea.Grid, [EnergyRole.GridImportPower, EnergyRole.GridExportPower], cancellationToken);
        var samples = history is null ? [] : NetPowerHistory(history);
        return await WithEnergyTodayAsync(new GridAreaData(import, export)
        {
            NetPowerHistory = samples,
            PowerHistoryUnavailable = history is null || samples.Count(sample => sample.Watts is not null) < 2
        }, options, cancellationToken);
    }

    private static SolarAreaData WithPowerHistory(SolarAreaData solar, PowerHistoryCache? history) => solar with
    {
        PowerHistory = history is null ? [] : history.Samples[EnergyRole.SolarProductionPower]
            .Where(sample => !sample.IsInitial)
            .TakeLast(15)
            .Select(sample => new PowerSample(sample.TimestampUtc, sample.Watts)).ToArray(),
        PowerHistoryUnavailable = history is null || history.Samples[EnergyRole.SolarProductionPower]
            .Where(sample => !sample.IsInitial).TakeLast(15).Count(sample => sample.Watts is not null) < 2
    };

    private async Task<PowerHistoryCache?> ReadPowerHistoryPartAsync(
        EnergyRuntimeOptions options, EnergyArea area, EnergyRole[] roles, CancellationToken cancellationToken)
    {
        try
        {
            var mappings = roles.ToDictionary(role => role, role =>
                configuration.TryGetEntityId(options, role, out var id)
                    ? id : throw new EnergyDataUnavailableException("power-history-entity-mapping-missing"));
            var settings = JsonSerializer.Serialize(new { options.HomeAssistant, mappings });
            var now = timeProvider.GetUtcNow();
            // Home Assistant stores microseconds, so the initial state at the start time loses the last tick digit.
            now = now.AddTicks(-(now.Ticks % 10));
            _powerHistories.TryGetValue(area, out var previous);
            if (previous is not null && (previous.Configuration != settings || previous.RetrievedAtUtc > now))
            {
                previous = null;
            }
            if (previous?.RetrievedAtUtc == now)
            {
                return previous;
            }

            PowerHistoryCache? result = null;
            foreach (var lookback in new[] { TimeSpan.FromHours(1), TimeSpan.FromDays(1), TimeSpan.FromDays(10) })
            {
                // Re-read the retained tail so delayed Recorder writes are not skipped.
                var start = previous is null ? now - lookback : previous.Samples.Values
                    .SelectMany(series => series).Where(sample => !sample.IsInitial)
                    .Select(sample => sample.TimestampUtc).DefaultIfEmpty(previous.RetrievedAtUtc).Min();
                var response = await entityClient.ReadHistoryAsync(
                    mappings.Values.ToArray(), start, now, previous is null, cancellationToken);
                var samples = ParsePowerHistory(response, mappings, start, now, previous is null);
                if (previous is not null)
                {
                    samples = roles.ToDictionary(role => role, role => previous.Samples[role]
                        .Concat(samples[role]).GroupBy(sample => sample.TimestampUtc)
                        .Select(group => group.Last()).OrderBy(sample => sample.TimestampUtc).TakeLast(16).ToArray());
                }

                result = new PowerHistoryCache(settings, now, samples);
                var hasEnoughSamples = area == EnergyArea.Grid
                    ? NetPowerHistory(result).Count >= 15
                    : samples.Values.All(series => series.Count(sample => !sample.IsInitial) >= 15);
                if (previous is not null || hasEnoughSamples)
                {
                    break;
                }
            }

            if (result is null || result.Samples.Values.Any(series => series.All(sample => sample.Watts is null)))
            {
                throw new EnergyDataUnavailableException("power-history-empty");
            }

            _powerHistories[area] = result;
            return result;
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
        JsonElement response, Dictionary<EnergyRole, string> mappings, DateTimeOffset start, DateTimeOffset end,
        bool includeInitialState)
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
                        !TryNormalizeUnit(mapping.Key, unit.GetString(), number, out var normalized) || normalized < 0)
                    {
                        throw new EnergyDataUnavailableException("unsupported-power-history-unit-or-value");
                    }

                    watts = normalized;
                }
                else if (value.GetString() is not ("unknown" or "unavailable"))
                {
                    throw new EnergyDataUnavailableException("invalid-power-history-value");
                }

                samples[mapping.Key].Add(new HistoricalPower(timestamp, watts, includeInitialState && timestamp == start));
            }
        }

        return samples.ToDictionary(pair => pair.Key, pair => pair.Value
            .GroupBy(sample => sample.TimestampUtc).Select(group => group.Last())
            .OrderBy(sample => sample.TimestampUtc).TakeLast(16).ToArray());
    }

    private static IReadOnlyList<PowerSample> NetPowerHistory(PowerHistoryCache history)
    {
        var events = history.Samples[EnergyRole.GridImportPower].Select(sample => (Role: EnergyRole.GridImportPower, Sample: sample))
            .Concat(history.Samples[EnergyRole.GridExportPower].Select(sample => (Role: EnergyRole.GridExportPower, Sample: sample)))
            .GroupBy(item => item.Sample.TimestampUtc).OrderBy(group => group.Key);
        decimal? import = null;
        decimal? export = null;
        var result = new List<PowerSample>();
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

            if (group.Any(item => !item.Sample.IsInitial))
            {
                result.Add(new PowerSample(group.Key,
                    import is { } importWatts && export is { } exportWatts && importWatts >= 0 && exportWatts >= 0
                        ? importWatts - exportWatts : null));
            }
        }

        return result.TakeLast(15).ToArray();
    }

    private sealed record HistoricalPower(DateTimeOffset TimestampUtc, decimal? Watts, bool IsInitial);
    private sealed record PowerHistoryCache(
        string Configuration, DateTimeOffset RetrievedAtUtc, Dictionary<EnergyRole, HistoricalPower[]> Samples);
}
