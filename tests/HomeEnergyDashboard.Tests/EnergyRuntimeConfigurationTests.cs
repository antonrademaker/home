using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using HomeEnergyDashboard.Infrastructure.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeEnergyDashboard.Tests;

public sealed class EnergyRuntimeConfigurationTests
{
    [Fact]
    public async Task Home_assistant_mode_fails_startup_when_required_runtime_settings_are_missing()
    {
        var root = CreateConfiguration(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "http://ha.example/"
        });
        var configuration = new EnergyRuntimeConfiguration(root);
        var startupCheck = new EnergyConfigurationStartupCheck(
            configuration,
            NullLogger<EnergyConfigurationStartupCheck>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => startupCheck.StartAsync(CancellationToken.None));

        Assert.Contains("Energy:HomeAssistant:Token", error.Message);
        Assert.DoesNotContain("secret", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Home_assistant_mode_rejects_invalid_urls_without_echoing_runtime_values()
    {
        const string privateValue = "synthetic-private-value";
        var root = CreateConfiguration(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = privateValue,
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "true"
        });
        var runtime = new EnergyRuntimeConfiguration(root);

        var error = runtime.ValidateStartup(runtime.Read());

        Assert.Contains("BaseUrl", error);
        Assert.DoesNotContain(privateValue, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Home_assistant_mode_requires_explicit_provider_coverage_confirmation()
    {
        var root = CreateConfiguration(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "HomeAssistant",
            ["Energy:HomeAssistant:BaseUrl"] = "https://ha.example/",
            ["Energy:HomeAssistant:Token"] = "synthetic-test-token",
            ["Energy:ProviderCoverageConfirmed"] = "false"
        });
        var runtime = new EnergyRuntimeConfiguration(root);

        var error = runtime.ValidateStartup(runtime.Read());

        Assert.Contains("ProviderCoverageConfirmed", error);
        Assert.DoesNotContain("synthetic-test-token", error);
    }

    [Fact]
    public void Role_mapping_is_runtime_configured_and_missing_roles_do_not_fall_back()
    {
        var root = CreateConfiguration(new Dictionary<string, string?>
        {
            ["Energy:EntityMappings:GridImportPower"] = "sensor.synthetic_grid_import"
        });
        var runtime = new EnergyRuntimeConfiguration(root);
        var options = runtime.Read();

        Assert.True(runtime.TryGetEntityId(options, EnergyRole.GridImportPower, out var entityId));
        Assert.Equal("sensor.synthetic_grid_import", entityId);
        Assert.False(runtime.TryGetEntityId(options, EnergyRole.GridExportPower, out _));
        Assert.Null(runtime.ValidateArea(options, EnergyArea.Grid));
    }

    [Fact]
    public void Invalid_entity_mapping_invalidates_only_its_area()
    {
        var root = CreateConfiguration(new Dictionary<string, string?>
        {
            ["Energy:EntityMappings:SolarProductionPower"] = "not-an-entity"
        });
        var runtime = new EnergyRuntimeConfiguration(root);
        var options = runtime.Read();

        Assert.Equal("invalid-entity-mapping", runtime.ValidateArea(options, EnergyArea.Solar));
        Assert.Null(runtime.ValidateArea(options, EnergyArea.Grid));
    }

    [Fact]
    public async Task Reloaded_synthetic_settings_apply_without_rebuilding()
    {
        var root = CreateConfiguration(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "Synthetic",
            ["Energy:Scenario"] = "Normal"
        });
        var source = new SyntheticEnergyDataSource(
            new EnergyRuntimeConfiguration(root),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero)));

        root["Energy:Scenario"] = "Charging";
        root.Reload();

        var area = (VehicleAreaData)await source.ReadAreaAsync(EnergyArea.Vehicle, CancellationToken.None);

        Assert.Equal(3600m, area.ChargingPower.Value);
    }

    [Fact]
    public void Polling_intervals_are_runtime_bound_and_validated_per_area()
    {
        var root = CreateConfiguration(new Dictionary<string, string?>
        {
            ["Energy:Mode"] = "Synthetic",
            ["Energy:Scenario"] = "Normal",
            ["Energy:Polling:PricesSeconds"] = "120",
            ["Energy:Polling:SolarSeconds"] = "30",
            ["Energy:Polling:GridSeconds"] = "0",
            ["Energy:Polling:VehicleSeconds"] = "45"
        });
        var runtime = new EnergyRuntimeConfiguration(root);
        var options = runtime.Read();

        Assert.Equal(TimeSpan.FromSeconds(120), runtime.GetPollingInterval(options, EnergyArea.Prices));
        Assert.Equal(TimeSpan.FromSeconds(30), runtime.GetPollingInterval(options, EnergyArea.Solar));
        Assert.Equal(TimeSpan.FromSeconds(45), runtime.GetPollingInterval(options, EnergyArea.Vehicle));
        Assert.Equal("invalid-polling-interval", runtime.ValidateArea(options, EnergyArea.Grid));
        Assert.Null(runtime.ValidateArea(options, EnergyArea.Solar));
    }

    [Fact]
    public void Expensive_price_cutoff_uses_a_default_and_can_be_overridden_at_runtime()
    {
        var defaults = new EnergyRuntimeConfiguration(CreateConfiguration(new Dictionary<string, string?>()))
            .Read();
        var configured = new EnergyRuntimeConfiguration(CreateConfiguration(new Dictionary<string, string?>
        {
            ["Energy:Presentation:ExpensivePriceCutoff"] = "1.75"
        })).Read();

        Assert.Equal(1.25m, defaults.Presentation.ExpensivePriceCutoff);
        Assert.Equal(1.75m, configured.Presentation.ExpensivePriceCutoff);
    }

    private static IConfigurationRoot CreateConfiguration(IDictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
