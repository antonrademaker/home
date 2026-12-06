using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed partial class HomeAssistantEnergyDataSource
{
    private readonly ConcurrentDictionary<EnergyRole, MeasurementHistoryCache> _measurementHistories = new();

    private async Task<VehicleAreaData> ReadVehicleAreaAsync(
        EnergyRuntimeOptions options, CancellationToken cancellationToken)
    {
        var charging = await ReadMeasurementAsync(options, EnergyRole.VehicleChargingPower, MeasurementUnit.Watt, cancellationToken);
        var battery = await ReadMeasurementAsync(options, EnergyRole.VehicleBatteryPercentage, MeasurementUnit.Percent, cancellationToken);
        var range = await ReadOptionalMeasurementAsync(options, EnergyRole.VehicleRange, MeasurementUnit.Kilometer, cancellationToken);
        var climate = await ReadOptionalMeasurementAsync(options, EnergyRole.VehicleClimateActive, MeasurementUnit.State, cancellationToken);
        var history = await ReadMeasurementHistoryAsync(options, EnergyRole.VehicleBatteryPercentage, cancellationToken);
        return new VehicleAreaData(charging, battery)
        {
            Range = range,
            ClimateActive = climate,
            BatteryHistory = history ?? [],
            BatteryHistoryUnavailable = history is null
        };
    }

    private async Task<WeatherAreaData> ReadWeatherAreaAsync(
        EnergyRuntimeOptions options, CancellationToken cancellationToken)
    {
        var temperature = await ReadOptionalMeasurementAsync(options, EnergyRole.OutsideTemperature, MeasurementUnit.Celsius, cancellationToken);
        var rain = await ReadOptionalMeasurementAsync(options, EnergyRole.RainRate, MeasurementUnit.MillimetersPerHour, cancellationToken);
        var cooling = await ReadOptionalMeasurementAsync(options, EnergyRole.OpenWindowsForCooling, MeasurementUnit.State, cancellationToken);
        var temperatureHistory = await ReadMeasurementHistoryAsync(options, EnergyRole.OutsideTemperature, cancellationToken);
        var rainHistory = await ReadMeasurementHistoryAsync(options, EnergyRole.RainRate, cancellationToken);
        return new WeatherAreaData(temperature, rain, cooling)
        {
            TemperatureHistory = temperatureHistory ?? [],
            RainHistory = rainHistory ?? [],
            TemperatureHistoryUnavailable = temperatureHistory is null,
            RainHistoryUnavailable = rainHistory is null,
            CoolingAdviceInputs = await ReadAdviceInputsAsync(options.CoolingAdviceInputs, cancellationToken)
        };
    }

    private async Task<IReadOnlyList<AdviceInput>> ReadAdviceInputsAsync(
        IReadOnlyList<string> entityIds, CancellationToken cancellationToken)
    {
        var inputs = new List<AdviceInput>(entityIds.Count);
        foreach (var entityId in entityIds)
        {
            try
            {
                var state = await entityClient.ReadStateAsync(entityId, cancellationToken);
                var value = state.State is "unknown" or "unavailable" ? null : state.State;
                inputs.Add(new AdviceInput(state.FriendlyName ?? entityId, value, state.UnitOfMeasurement));
                continue;
            }
            catch (EnergyDataUnavailableException exception)
            {
                logger?.LogWarning("Cooling advice input unavailable ({DiagnosticCode}).", exception.DiagnosticCode);
            }
            catch (HttpRequestException)
            {
                logger?.LogWarning("Cooling advice input request failed.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning("Cooling advice input request timed out.");
            }

            inputs.Add(new AdviceInput(entityId, null, null));
        }

        return inputs;
    }

    private async Task<Measurement> ReadOptionalMeasurementAsync(
        EnergyRuntimeOptions options, EnergyRole role, MeasurementUnit unit, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadMeasurementAsync(options, role, unit, cancellationToken);
        }
        catch (EnergyDataUnavailableException exception)
        {
            logger?.LogWarning("Dashboard reading {Role} unavailable ({DiagnosticCode}).", role, exception.DiagnosticCode);
        }
        catch (HttpRequestException)
        {
            logger?.LogWarning("Dashboard reading request for {Role} failed.", role);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("Dashboard reading request for {Role} timed out.", role);
        }

        return new Measurement(role, null, unit, MeasurementAvailability.Unavailable,
            "Home Assistant", null, null);
    }

    private async Task<IReadOnlyList<MeasurementSample>?> ReadMeasurementHistoryAsync(
        EnergyRuntimeOptions options, EnergyRole role, CancellationToken cancellationToken)
    {
        try
        {
            if (!configuration.TryGetEntityId(options, role, out var entityId))
            {
                throw new EnergyDataUnavailableException("reading-history-entity-mapping-missing");
            }

            var now = timeProvider.GetUtcNow();
            var settings = JsonSerializer.Serialize(new { options.HomeAssistant, entityId });
            if (_measurementHistories.TryGetValue(role, out var cached) &&
                cached.Configuration == settings && now >= cached.RetrievedAtUtc &&
                now - cached.RetrievedAtUtc < TimeSpan.FromMinutes(5))
            {
                return cached.Samples;
            }

            var start = now.AddHours(-24);
            var response = await entityClient.ReadHistoryAsync([entityId], start, now, true, cancellationToken);
            var samples = ParseMeasurementHistory(response, entityId, role, start, now);
            if (samples.Count(sample => sample.Value is not null) < 2)
            {
                throw new EnergyDataUnavailableException("reading-history-empty");
            }

            _measurementHistories[role] = new MeasurementHistoryCache(settings, now, samples);
            return samples;
        }
        catch (EnergyDataUnavailableException exception)
        {
            logger?.LogWarning("Dashboard history {Role} unavailable ({DiagnosticCode}).", role, exception.DiagnosticCode);
        }
        catch (HttpRequestException)
        {
            logger?.LogWarning("Dashboard history request for {Role} failed.", role);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("Dashboard history request for {Role} timed out.", role);
        }

        return null;
    }

    private static IReadOnlyList<MeasurementSample> ParseMeasurementHistory(
        JsonElement response, string entityId, EnergyRole role, DateTimeOffset start, DateTimeOffset end)
    {
        var samples = new List<MeasurementSample>();
        foreach (var series in response.EnumerateArray())
        {
            if (series.ValueKind != JsonValueKind.Array)
            {
                throw new EnergyDataUnavailableException("invalid-reading-history");
            }

            foreach (var state in series.EnumerateArray())
            {
                if (state.ValueKind != JsonValueKind.Object ||
                    !state.TryGetProperty("entity_id", out var entity) || entity.ValueKind != JsonValueKind.String ||
                    entity.GetString() != entityId ||
                    !state.TryGetProperty("last_updated", out var updated) || !TryParseExplicitOffset(updated, out var timestamp) ||
                    timestamp > end ||
                    !state.TryGetProperty("state", out var value) || value.ValueKind != JsonValueKind.String)
                {
                    throw new EnergyDataUnavailableException("invalid-reading-history");
                }

                decimal? normalized = null;
                if (decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    if (!state.TryGetProperty("attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Object ||
                        !attributes.TryGetProperty("unit_of_measurement", out var unit) || unit.ValueKind != JsonValueKind.String ||
                        !TryNormalizeUnit(role, unit.GetString(), number, out var result))
                    {
                        throw new EnergyDataUnavailableException("unsupported-reading-history-unit-or-value");
                    }

                    normalized = result;
                }
                else if (value.GetString() is not ("unknown" or "unavailable"))
                {
                    throw new EnergyDataUnavailableException("invalid-reading-history-value");
                }

                samples.Add(new MeasurementSample(timestamp < start ? start : timestamp, normalized));
            }
        }

        // Retain availability transitions while bounding dense sensor history to five-minute samples.
        var ordered = samples.GroupBy(sample => sample.TimestampUtc).Select(group => group.Last())
            .OrderBy(sample => sample.TimestampUtc).ToArray();
        var resultSamples = new List<MeasurementSample>();
        for (var index = 0; index < ordered.Length; index++)
        {
            var sample = ordered[index];
            if (index == 0 || index == ordered.Length - 1 ||
                sample.Value is null || ordered[index - 1].Value is null ||
                sample.TimestampUtc.ToUnixTimeSeconds() / 300 != ordered[index + 1].TimestampUtc.ToUnixTimeSeconds() / 300)
            {
                resultSamples.Add(sample);
            }
        }

        if (resultSamples.Count > 0 && resultSamples[^1].TimestampUtc < end)
        {
            resultSamples.Add(new MeasurementSample(end, resultSamples[^1].Value));
        }

        return resultSamples;
    }

    private sealed record MeasurementHistoryCache(
        string Configuration, DateTimeOffset RetrievedAtUtc, IReadOnlyList<MeasurementSample> Samples);
}
