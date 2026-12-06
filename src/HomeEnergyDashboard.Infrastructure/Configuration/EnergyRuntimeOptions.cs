namespace HomeEnergyDashboard.Infrastructure.Configuration;

public sealed class EnergyRuntimeOptions
{
    public string Mode { get; set; } = "Synthetic";
    public string Scenario { get; set; } = "Normal";
    public bool ProviderCoverageConfirmed { get; set; }
    public string PricingBasis { get; set; } = "Unknown";
    public HomeAssistantRuntimeOptions HomeAssistant { get; set; } = new();
    public Dictionary<string, string> EntityMappings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public PollingRuntimeOptions Polling { get; set; } = new();
    public PresentationRuntimeOptions Presentation { get; set; } = new();
    public SolarRuntimeOptions Solar { get; set; } = new();
    public List<string> CoolingAdviceInputs { get; set; } = [];
    public EnergyUsageRuntimeOptions EnergyUsage { get; set; } = new();
}

public sealed class EnergyUsageRuntimeOptions
{
    public List<string> ImportEntities { get; set; } = [];
    public List<string> ExportEntities { get; set; } = [];
}

public sealed class SolarRuntimeOptions
{
    public string? ForecastEntryId { get; set; }
    public int RefreshSeconds { get; set; } = 900;
    public int HistoryDays { get; set; } = 30;
    public ForecastAttributionRuntimeOptions WeatherAttribution { get; set; } = new();
    public ForecastAttributionRuntimeOptions CloudAttribution { get; set; } = new();
}

public sealed class ForecastAttributionRuntimeOptions
{
    public string? Name { get; set; }
    public string? Url { get; set; }
    public string? LicenseUrl { get; set; }
}

public sealed class HomeAssistantRuntimeOptions
{
    public string? BaseUrl { get; set; }
    public string? Token { get; set; }
}

public sealed class PollingRuntimeOptions
{
    public int PricesSeconds { get; set; } = 300;
    public int SolarSeconds { get; set; } = 30;
    public int GridSeconds { get; set; } = 15;
    public int VehicleSeconds { get; set; } = 30;
    public int WeatherSeconds { get; set; } = 30;
}

public sealed class PresentationRuntimeOptions
{
    public const decimal DefaultExpensivePriceCutoff = 1.25m;

    public string Locale { get; set; } = "nl-NL";
    public string TimeZone { get; set; } = "UTC";
    public decimal ExpensivePriceCutoff { get; set; } = DefaultExpensivePriceCutoff;
    public string? CoolingAdviceExplanation { get; set; }
}
