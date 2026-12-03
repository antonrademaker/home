using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.SharedUI;

public sealed record ReadingDisplayValue(
    decimal Value,
    MeasurementUnit Unit,
    MeasurementAvailability Availability,
    bool ShowSign = false,
    DateTimeOffset? RetrievedAtUtc = null);
