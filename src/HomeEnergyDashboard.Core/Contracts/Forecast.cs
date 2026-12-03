namespace HomeEnergyDashboard.Core.Contracts;

public sealed record Forecast
{
    public Forecast(
        EnergyRole role,
        ForecastQuantity quantity,
        decimal value,
        MeasurementUnit unit,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        string source,
        DateTimeOffset? generatedAtUtc,
        DateTimeOffset retrievedAtUtc)
    {
        if (periodEndUtc <= periodStartUtc)
        {
            throw new ArgumentOutOfRangeException(nameof(periodEndUtc), "Forecast period end must be after its start.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        Role = role;
        Quantity = quantity;
        Value = value;
        Unit = unit;
        PeriodStartUtc = periodStartUtc.ToUniversalTime();
        PeriodEndUtc = periodEndUtc.ToUniversalTime();
        Source = source;
        GeneratedAtUtc = generatedAtUtc?.ToUniversalTime();
        RetrievedAtUtc = retrievedAtUtc.ToUniversalTime();
    }

    public EnergyRole Role { get; }
    public ForecastQuantity Quantity { get; }
    public decimal Value { get; }
    public MeasurementUnit Unit { get; }
    public DateTimeOffset PeriodStartUtc { get; }
    public DateTimeOffset PeriodEndUtc { get; }
    public string Source { get; }
    public DateTimeOffset? GeneratedAtUtc { get; }
    public DateTimeOffset RetrievedAtUtc { get; }
}
