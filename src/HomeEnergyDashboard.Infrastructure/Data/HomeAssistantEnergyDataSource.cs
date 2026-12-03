using System.Globalization;
using System.Text.Json;
using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed partial class HomeAssistantEnergyDataSource(
    HomeAssistantEntityClient entityClient,
    EnergyRuntimeConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<HomeAssistantEnergyDataSource>? logger = null)
{
    public async Task<EnergyAreaData> ReadAreaAsync(EnergyArea area, CancellationToken cancellationToken)
    {
        var options = configuration.Read();
        if (!string.Equals(options.Mode, "HomeAssistant", StringComparison.OrdinalIgnoreCase))
        {
            throw new EnergyDataUnavailableException("home-assistant-mode-not-selected");
        }

        return area switch
        {
            EnergyArea.Prices => await ReadPriceAreaAsync(options, cancellationToken),
            EnergyArea.Solar => await ReadSolarAreaAsync(options, cancellationToken),
            EnergyArea.Grid => new GridAreaData(
                await ReadMeasurementAsync(
                    options,
                    EnergyRole.GridImportPower,
                    MeasurementUnit.Watt,
                    cancellationToken),
                await ReadMeasurementAsync(
                    options,
                    EnergyRole.GridExportPower,
                    MeasurementUnit.Watt,
                    cancellationToken)),
            EnergyArea.Vehicle => new VehicleAreaData(
                await ReadMeasurementAsync(
                    options,
                    EnergyRole.VehicleChargingPower,
                    MeasurementUnit.Watt,
                    cancellationToken),
                await ReadMeasurementAsync(
                    options,
                    EnergyRole.VehicleBatteryPercentage,
                    MeasurementUnit.Percent,
                    cancellationToken)),
            _ => throw new ArgumentOutOfRangeException(nameof(area))
        };
    }

    private async Task<PriceAreaData> ReadPriceAreaAsync(
        EnergyRuntimeOptions options,
        CancellationToken cancellationToken)
    {
        if (!configuration.TryGetEntityId(options, EnergyRole.ElectricityPriceIntervals, out var entityId))
        {
            throw new EnergyDataUnavailableException("price-entity-mapping-missing");
        }

        if (!Enum.TryParse<PricingBasis>(options.PricingBasis, true, out var pricingBasis) ||
            pricingBasis == PricingBasis.Unknown)
        {
            throw new EnergyDataUnavailableException("price-basis-unverified");
        }

        var state = await entityClient.ReadStateAsync(entityId, cancellationToken);
        if (!string.Equals(state.UnitOfMeasurement, "€/kWh", StringComparison.Ordinal))
        {
            throw new EnergyDataUnavailableException("unsupported-price-unit");
        }

        if (state.PriceIntervalsAttribute is not { } attribute ||
            attribute.ValueKind != JsonValueKind.Array)
        {
            throw new EnergyDataUnavailableException("price-intervals-unavailable");
        }

        var retrievedAt = timeProvider.GetUtcNow();
        var intervals = new List<PriceInterval>();
        foreach (var priceElement in attribute.EnumerateArray())
        {
            if (!TryParsePriceInterval(priceElement, out var startUtc, out var endUtc, out var price))
            {
                throw new EnergyDataUnavailableException("invalid-price-interval");
            }

            intervals.Add(new PriceInterval(
                startUtc,
                endUtc,
                price,
                "EUR",
                pricingBasis,
                MeasurementAvailability.Available,
                "Home Assistant",
                state.LastUpdatedUtc,
                retrievedAt));
        }

        if (intervals.Count == 0)
        {
            throw new EnergyDataUnavailableException("price-intervals-unavailable");
        }

        return new PriceAreaData(
            intervals,
            retrievedAt.AddHours(24),
            intervals.Max(interval => interval.EndUtc));
    }

    private static bool TryParsePriceInterval(
        JsonElement element,
        out DateTimeOffset startUtc,
        out DateTimeOffset endUtc,
        out decimal price)
    {
        startUtc = default;
        endUtc = default;
        price = default;

        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("from", out var fromElement) ||
            !TryParseExplicitOffset(fromElement, out startUtc) ||
            !element.TryGetProperty("till", out var tillElement) ||
            !TryParseExplicitOffset(tillElement, out endUtc) ||
            endUtc <= startUtc ||
            !element.TryGetProperty("price", out var priceElement) ||
            priceElement.ValueKind != JsonValueKind.Number ||
            !priceElement.TryGetDecimal(out price))
        {
            return false;
        }

        return true;
    }

    private static bool TryParseExplicitOffset(JsonElement element, out DateTimeOffset value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.String ||
            element.GetString() is not { } timestamp ||
            !HasExplicitOffset(timestamp) ||
            !DateTimeOffset.TryParse(
                timestamp,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out value))
        {
            return false;
        }

        value = value.ToUniversalTime();
        return true;
    }

    private static bool HasExplicitOffset(string timestamp)
    {
        if (timestamp.EndsWith('Z') || timestamp.EndsWith('z'))
        {
            return true;
        }

        var offsetStart = timestamp.Length - 6;
        return offsetStart >= 0 &&
            timestamp[offsetStart] is '+' or '-' &&
            char.IsAsciiDigit(timestamp[offsetStart + 1]) &&
            char.IsAsciiDigit(timestamp[offsetStart + 2]) &&
            timestamp[offsetStart + 3] == ':' &&
            char.IsAsciiDigit(timestamp[offsetStart + 4]) &&
            char.IsAsciiDigit(timestamp[offsetStart + 5]);
    }

    private async Task<Measurement> ReadMeasurementAsync(
        EnergyRuntimeOptions options,
        EnergyRole role,
        MeasurementUnit expectedUnit,
        CancellationToken cancellationToken)
    {
        if (!configuration.TryGetEntityId(options, role, out var entityId))
        {
            return new Measurement(
                role,
                null,
                expectedUnit,
                MeasurementAvailability.Unavailable,
                "Home Assistant",
                null,
                null);
        }

        var state = await entityClient.ReadStateAsync(entityId, cancellationToken);
        var retrievedAt = timeProvider.GetUtcNow();
        if (!decimal.TryParse(
                state.State,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value) ||
            !TryNormalizeUnit(role, state.UnitOfMeasurement, value, out var normalizedValue))
        {
            return new Measurement(
                role,
                null,
                expectedUnit,
                MeasurementAvailability.Unavailable,
                "Home Assistant",
                retrievedAt,
                state.LastUpdatedUtc);
        }

        return new Measurement(
            role,
            normalizedValue,
            expectedUnit,
            MeasurementAvailability.Available,
            "Home Assistant",
            retrievedAt,
            state.LastUpdatedUtc);
    }

    private static bool TryNormalizeUnit(
        EnergyRole role,
        string? sourceUnit,
        decimal value,
        out decimal normalizedValue)
    {
        normalizedValue = value;
        if (role is EnergyRole.SolarProductionPower or
            EnergyRole.GridImportPower or
            EnergyRole.GridExportPower or
            EnergyRole.VehicleChargingPower)
        {
            if (sourceUnit is "W" or "w")
            {
                return true;
            }

            if (sourceUnit is "kW" or "kw")
            {
                normalizedValue = value * 1000m;
                return true;
            }

            return false;
        }

        return role == EnergyRole.VehicleBatteryPercentage &&
            sourceUnit is "%" or "percent";
    }
}
