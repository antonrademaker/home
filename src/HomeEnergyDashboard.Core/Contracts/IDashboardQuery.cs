namespace HomeEnergyDashboard.Core.Contracts;

public interface IDashboardQuery
{
    DashboardSnapshot GetSnapshot();
}
