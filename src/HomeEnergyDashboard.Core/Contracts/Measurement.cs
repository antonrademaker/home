namespace HomeEnergyDashboard.Core.Contracts;

public sealed record PowerSample(DateTimeOffset TimestampUtc, decimal? Watts);

public sealed record MeasurementSample(DateTimeOffset TimestampUtc, decimal? Value);

public enum MeasurementAvailability
{
    Available,
    Stale,
    Unavailable
}

public sealed record Measurement
{
    public Measurement(
        EnergyRole role,
        decimal? value,
        MeasurementUnit unit,
        MeasurementAvailability availability,
        string source,
        DateTimeOffset? retrievedAtUtc,
        DateTimeOffset? sourceTimestampUtc)
    {
        if (availability == MeasurementAvailability.Unavailable && value is not null)
        {
            throw new ArgumentException("Unavailable measurements cannot contain a value.", nameof(value));
        }

        if (availability != MeasurementAvailability.Unavailable && value is null)
        {
            throw new ArgumentException("Available measurements require a value.", nameof(value));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        Role = role;
        Value = value;
        Unit = unit;
        Availability = availability;
        Source = source;
        RetrievedAtUtc = retrievedAtUtc?.ToUniversalTime();
        SourceTimestampUtc = sourceTimestampUtc?.ToUniversalTime();
    }

    public EnergyRole Role { get; }
    public decimal? Value { get; }
    public MeasurementUnit Unit { get; }
    public MeasurementAvailability Availability { get; }
    public string Source { get; }
    public DateTimeOffset? RetrievedAtUtc { get; }
    public DateTimeOffset? SourceTimestampUtc { get; }
}
