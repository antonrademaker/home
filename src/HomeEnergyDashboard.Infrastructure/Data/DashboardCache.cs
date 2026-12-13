using System.Collections.Concurrent;
using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed class DashboardCache
{
    private readonly ConcurrentDictionary<EnergyArea, CacheEntry> _entries = new();

    public DashboardCache()
    {
        foreach (var area in Enum.GetValues<EnergyArea>())
        {
            _entries[area] = new CacheEntry(null, AreaAvailability.Loading, null, null);
        }
    }

    public void SetSuccess(EnergyArea area, EnergyAreaData data, DateTimeOffset retrievedAtUtc)
    {
        if (data.Area != area)
        {
            throw new ArgumentException("Source data area does not match the cache key.", nameof(data));
        }

        _entries[area] = new CacheEntry(data, AreaAvailability.Available, retrievedAtUtc.ToUniversalTime(), null);
    }

    public void SetFailure(EnergyArea area, string diagnosticCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticCode);
        _entries.AddOrUpdate(
            area,
            _ => new CacheEntry(null, AreaAvailability.Unavailable, null, diagnosticCode),
            (_, previous) => previous.Data is null
                ? previous with { Availability = AreaAvailability.Unavailable, DiagnosticCode = diagnosticCode }
                : previous with { Availability = AreaAvailability.Stale, DiagnosticCode = diagnosticCode });
    }

    public DashboardSnapshot GetSnapshot() => new(
        GetArea<PriceAreaData>(EnergyArea.Prices),
        GetArea<SolarAreaData>(EnergyArea.Solar),
        GetArea<GridAreaData>(EnergyArea.Grid),
        GetArea<VehicleAreaData>(EnergyArea.Vehicle))
    {
        Weather = GetArea<WeatherAreaData>(EnergyArea.Weather)
    };

    internal DateTimeOffset? GetLastSuccess(EnergyArea area) => _entries[area].RetrievedAtUtc;

    private AreaSnapshot<T> GetArea<T>(EnergyArea area) where T : EnergyAreaData
    {
        var entry = _entries[area];
        var data = entry.Data as T;
        return new AreaSnapshot<T>(
            data,
            entry.Availability,
            entry.RetrievedAtUtc,
            entry.DiagnosticCode);
    }

    private sealed record CacheEntry(
        EnergyAreaData? Data,
        AreaAvailability Availability,
        DateTimeOffset? RetrievedAtUtc,
        string? DiagnosticCode);
}
