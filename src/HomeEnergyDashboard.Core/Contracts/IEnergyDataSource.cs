namespace HomeEnergyDashboard.Core.Contracts;

public interface IEnergyDataSource
{
    Task<EnergyAreaData> ReadAreaAsync(EnergyArea area, CancellationToken cancellationToken);
}
