using System.Globalization;
using System.Resources;

namespace HomeEnergyDashboard.SharedUI.Resources;

public static class DashboardText
{
    private static readonly ResourceManager ResourceManager = new(
        "HomeEnergyDashboard.SharedUI.Resources.DashboardText",
        typeof(DashboardText).Assembly);

    public static string Get(string key, string locale)
    {
        var culture = CultureInfo.GetCultureInfo(locale);
        return ResourceManager.GetString(key, culture) ?? key;
    }
}
