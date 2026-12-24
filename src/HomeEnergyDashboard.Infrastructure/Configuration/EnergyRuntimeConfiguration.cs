using System.Text.RegularExpressions;
using HomeEnergyDashboard.Core.Contracts;
using Microsoft.Extensions.Configuration;

namespace HomeEnergyDashboard.Infrastructure.Configuration;

public sealed partial class EnergyRuntimeConfiguration(IConfiguration configuration)
{
    public EnergyRuntimeOptions Read() =>
        configuration.GetSection("Energy").Get<EnergyRuntimeOptions>() ?? new EnergyRuntimeOptions();

    public string? ValidateStartup(EnergyRuntimeOptions options)
    {
        if (string.Equals(options.Mode, "Synthetic", StringComparison.OrdinalIgnoreCase))
        {
            return IsValidScenario(options.Scenario) ? null : "Energy:Scenario is not supported.";
        }

        if (!string.Equals(options.Mode, "HomeAssistant", StringComparison.OrdinalIgnoreCase))
        {
            return "Energy:Mode must be Synthetic or HomeAssistant.";
        }

        if (!Uri.TryCreate(options.HomeAssistant.BaseUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseUri.UserInfo))
        {
            return "Energy:HomeAssistant:BaseUrl must be an absolute HTTP or HTTPS URL without embedded credentials.";
        }

        if (string.IsNullOrWhiteSpace(options.HomeAssistant.Token))
        {
            return "Energy:HomeAssistant:Token is required in HomeAssistant mode.";
        }

        if (!options.ProviderCoverageConfirmed)
        {
            return "Energy:ProviderCoverageConfirmed must be true before real data can be enabled.";
        }

        return null;
    }

    public string? ValidateArea(EnergyRuntimeOptions options, EnergyArea area)
    {
        var pollingSeconds = area switch
        {
            EnergyArea.Prices => options.Polling.PricesSeconds,
            EnergyArea.Solar => options.Polling.SolarSeconds,
            EnergyArea.Grid => options.Polling.GridSeconds,
            EnergyArea.Vehicle => options.Polling.VehicleSeconds,
            EnergyArea.Weather => options.Polling.WeatherSeconds,
            _ => 0
        };

        if (pollingSeconds is < 1 or > 3600)
        {
            return "invalid-polling-interval";
        }

        if (area == EnergyArea.Solar &&
            (options.Solar.RefreshSeconds is < 60 or > 3600 ||
             options.Solar.HistoryDays is < 1 or > 90))
        {
            return "invalid-solar-settings";
        }

        foreach (var role in RolesFor(area))
        {
            if (options.EntityMappings.TryGetValue(role.ToString(), out var entityId) &&
                !EntityIdPattern().IsMatch(entityId))
            {
                return "invalid-entity-mapping";
            }
        }

        if (area == EnergyArea.Weather &&
            (options.CoolingAdviceInputs.Count > 10 ||
             options.CoolingAdviceInputs.Any(entityId => !EntityIdPattern().IsMatch(entityId))))
        {
            return "invalid-cooling-advice-inputs";
        }

        if (area == EnergyArea.Grid &&
            (options.EnergyUsage.ImportEntities.Count > 10 || options.EnergyUsage.ExportEntities.Count > 10 ||
             options.EnergyUsage.ImportEntities.Count == 0 && options.EnergyUsage.ExportEntities.Count > 0 ||
             options.EnergyUsage.ImportEntities.Concat(options.EnergyUsage.ExportEntities)
                 .Any(entityId => !EntityIdPattern().IsMatch(entityId))))
        {
            return "invalid-energy-usage-entities";
        }

        if (area == EnergyArea.Prices &&
            string.Equals(options.Mode, "HomeAssistant", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<PricingBasis>(options.PricingBasis, true, out var basis) ||
                basis == PricingBasis.Unknown)
            {
                return "price-basis-unverified";
            }
        }

        return null;
    }

    public TimeSpan GetPollingInterval(EnergyRuntimeOptions options, EnergyArea area)
    {
        var seconds = area switch
        {
            EnergyArea.Prices => options.Polling.PricesSeconds,
            EnergyArea.Solar => options.Polling.SolarSeconds,
            EnergyArea.Grid => options.Polling.GridSeconds,
            EnergyArea.Vehicle => options.Polling.VehicleSeconds,
            EnergyArea.Weather => options.Polling.WeatherSeconds,
            _ => throw new ArgumentOutOfRangeException(nameof(area))
        };

        return TimeSpan.FromSeconds(seconds);
    }

    public bool TryGetEntityId(EnergyRuntimeOptions options, EnergyRole role, out string entityId)
    {
        if (options.EntityMappings.TryGetValue(role.ToString(), out var configuredEntityId) &&
            EntityIdPattern().IsMatch(configuredEntityId))
        {
            entityId = configuredEntityId;
            return true;
        }

        entityId = string.Empty;
        return false;
    }

    public ForecastAttribution? GetForecastAttribution(ForecastAttributionRuntimeOptions attribution)
    {
        var name = attribution.Name?.Trim();
        var url = AttributionUrl(attribution.Url);
        var licenseUrl = AttributionUrl(attribution.LicenseUrl);
        return string.IsNullOrEmpty(name) || name.Length > 100 || name.Any(char.IsControl) ||
               url is null || licenseUrl is null
            ? null
            : new ForecastAttribution(name, url, licenseUrl);
    }

    private static Uri? AttributionUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.Host) &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) &&
        string.IsNullOrEmpty(uri.Fragment)
            ? uri
            : null;

    private static bool IsValidScenario(string scenario) =>
        Enum.TryParse<SyntheticScenario>(scenario, true, out _);

    private static IEnumerable<EnergyRole> RolesFor(EnergyArea area) => area switch
    {
        EnergyArea.Prices => [EnergyRole.ElectricityPriceIntervals],
        EnergyArea.Solar =>
        [
            EnergyRole.SolarProductionPower, EnergyRole.SolarProductionForecast,
            EnergyRole.SolarForecastRemainingToday, EnergyRole.SolarForecastTomorrow,
            EnergyRole.SolarProductionEnergy, EnergyRole.SolarForecastSnapshots, EnergyRole.WeatherForecast,
            EnergyRole.WeatherCloudForecast
        ],
        EnergyArea.Grid => [EnergyRole.GridImportPower, EnergyRole.GridExportPower, EnergyRole.GridNetPower],
        EnergyArea.Vehicle =>
        [
            EnergyRole.VehicleChargingPower, EnergyRole.VehicleBatteryPercentage,
            EnergyRole.VehicleRange, EnergyRole.VehicleClimateActive
        ],
        EnergyArea.Weather =>
        [
            EnergyRole.OutsideTemperature, EnergyRole.RainRate, EnergyRole.OpenWindowsForCooling
        ],
        _ => []
    };

    [GeneratedRegex("^[a-z0-9_]+\\.[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    internal static partial Regex EntityIdPattern();
}

public enum SyntheticScenario
{
    Normal,
    NegativePrices,
    Missing,
    Stale,
    Charging,
    Outage,
    Exporting
}
