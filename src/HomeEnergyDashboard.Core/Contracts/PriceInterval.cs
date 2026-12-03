namespace HomeEnergyDashboard.Core.Contracts;

public sealed record PriceInterval
{
    public PriceInterval(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        decimal? valuePerKilowattHour,
        string currency,
        PricingBasis pricingBasis,
        MeasurementAvailability availability,
        string source,
        DateTimeOffset? sourceTimestampUtc,
        DateTimeOffset retrievedAtUtc)
    {
        if (endUtc <= startUtc)
        {
            throw new ArgumentOutOfRangeException(nameof(endUtc), "Price interval end must be after its start.");
        }

        if (availability == MeasurementAvailability.Unavailable && valuePerKilowattHour is not null)
        {
            throw new ArgumentException("Unavailable price intervals cannot contain a value.", nameof(valuePerKilowattHour));
        }

        if (availability != MeasurementAvailability.Unavailable && valuePerKilowattHour is null)
        {
            throw new ArgumentException("Available price intervals require a value.", nameof(valuePerKilowattHour));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        StartUtc = startUtc.ToUniversalTime();
        EndUtc = endUtc.ToUniversalTime();
        ValuePerKilowattHour = valuePerKilowattHour;
        Currency = currency;
        PricingBasis = pricingBasis;
        Availability = availability;
        Source = source;
        SourceTimestampUtc = sourceTimestampUtc?.ToUniversalTime();
        RetrievedAtUtc = retrievedAtUtc.ToUniversalTime();
    }

    public DateTimeOffset StartUtc { get; }
    public DateTimeOffset EndUtc { get; }
    public decimal? ValuePerKilowattHour { get; }
    public string Currency { get; }
    public PricingBasis PricingBasis { get; }
    public MeasurementAvailability Availability { get; }
    public string Source { get; }
    public DateTimeOffset? SourceTimestampUtc { get; }
    public DateTimeOffset RetrievedAtUtc { get; }
}
