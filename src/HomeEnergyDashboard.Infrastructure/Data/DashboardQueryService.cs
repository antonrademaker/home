using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed class DashboardQueryService(DashboardCache cache) : IDashboardQuery
{
    public DashboardSnapshot GetSnapshot() => cache.GetSnapshot();
}
