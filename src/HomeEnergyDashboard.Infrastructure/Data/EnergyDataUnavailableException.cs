namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed class EnergyDataUnavailableException(string diagnosticCode) : Exception(diagnosticCode)
{
    public string DiagnosticCode { get; } = diagnosticCode;
}
