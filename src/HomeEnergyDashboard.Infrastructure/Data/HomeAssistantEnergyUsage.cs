using System.Text.Json;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed partial class HomeAssistantEnergyDataSource
{
    private EnergyUsageCache? _energyUsage;

    private async Task<GridAreaData> WithEnergyTodayAsync(
        GridAreaData grid, EnergyRuntimeOptions options, CancellationToken cancellationToken)
    {
        if (options.EnergyUsage.ImportEntities.Count == 0)
        {
            return grid;
        }

        var hours = await ReadEnergyTodayAsync(options, cancellationToken);
        return grid with
        {
            EnergyTodayConfigured = true,
            EnergyTodayUnavailable = hours is null,
            EnergyTodayObservedThroughUtc = hours?.RetrievedAtUtc,
            EnergyToday = hours?.Hours ?? []
        };
    }

    private async Task<EnergyUsageCache?> ReadEnergyTodayAsync(
        EnergyRuntimeOptions options, CancellationToken cancellationToken)
    {
        try
        {
            TimeZoneInfo timeZone;
            try
            {
                timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.Presentation.TimeZone);
            }
            catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                throw new EnergyDataUnavailableException("invalid-energy-usage-time-zone");
            }

            var imports = options.EnergyUsage.ImportEntities;
            var exports = options.EnergyUsage.ExportEntities;
            var solarId = configuration.TryGetEntityId(options, EnergyRole.SolarProductionEnergy, out var id) ? id : null;
            var now = timeProvider.GetUtcNow();
            var start = SolarComparisonBuilder.LocalMidnight(
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, timeZone).DateTime), timeZone);
            var settings = JsonSerializer.Serialize(new { options.HomeAssistant, imports, exports, solarId, start });
            if (_energyUsage is { } cached && cached.Configuration == settings &&
                now >= cached.RetrievedAtUtc && now - cached.RetrievedAtUtc < TimeSpan.FromMinutes(5))
            {
                return cached;
            }

            var ids = imports.Concat(exports).Append(solarId).OfType<string>().Distinct().ToArray();
            var response = await entityClient.ReadEnergyStatisticsAsync(ids, start, now, cancellationToken);
            if (!response.TryGetProperty("statistics", out var statistics) || statistics.ValueKind != JsonValueKind.Object)
            {
                throw new EnergyDataUnavailableException("energy-usage-statistics-unavailable");
            }

            var changes = ids.ToDictionary(entityId => entityId, entityId =>
                statistics.TryGetProperty(entityId, out var periods) ? ParseHourlyChanges(periods) : null);
            if (imports.Concat(exports).Any(entityId => changes[entityId] is null))
            {
                throw new EnergyDataUnavailableException("energy-usage-statistics-missing");
            }

            var solar = solarId is null ? null : changes[solarId];
            var meters = imports.Concat(exports).Select(entityId => changes[entityId]!).ToArray();
            var hours = meters.SelectMany(meter => meter.Keys).Distinct().Order()
                .Where(hour => meters.All(meter => meter.ContainsKey(hour)))
                .Select(hour => new EnergyUsageHour(
                    hour,
                    imports.Sum(entityId => changes[entityId]![hour]),
                    exports.Sum(entityId => changes[entityId]![hour]),
                    solar is not null && solar.TryGetValue(hour, out var solarHour) ? solarHour : null))
                .ToArray();
            _energyUsage = new EnergyUsageCache(settings, now, hours);
            return _energyUsage;
        }
        catch (EnergyDataUnavailableException exception)
        {
            logger?.LogWarning("Energy usage today unavailable ({DiagnosticCode}).", exception.DiagnosticCode);
        }
        catch (HttpRequestException)
        {
            logger?.LogWarning("Energy usage statistics request failed.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("Energy usage statistics request timed out.");
        }

        return null;
    }

    private static Dictionary<DateTimeOffset, decimal> ParseHourlyChanges(JsonElement periods)
    {
        if (periods.ValueKind != JsonValueKind.Array)
        {
            throw new EnergyDataUnavailableException("invalid-energy-usage-statistics");
        }

        var changes = new Dictionary<DateTimeOffset, decimal>();
        foreach (var period in periods.EnumerateArray())
        {
            if (period.ValueKind != JsonValueKind.Object ||
                !period.TryGetProperty("start", out var startElement) || !TryParseExplicitOffset(startElement, out var start) ||
                !period.TryGetProperty("end", out var endElement) || !TryParseExplicitOffset(endElement, out var end) ||
                end != start.AddHours(1) || changes.ContainsKey(start))
            {
                throw new EnergyDataUnavailableException("invalid-energy-usage-statistics");
            }

            if (OptionalNumber(period, "change") is { } change)
            {
                if (change < 0)
                {
                    throw new EnergyDataUnavailableException("invalid-energy-usage-statistics");
                }

                changes[start] = change;
            }
        }

        return changes;
    }

    private sealed record EnergyUsageCache(
        string Configuration, DateTimeOffset RetrievedAtUtc, IReadOnlyList<EnergyUsageHour> Hours);
}
