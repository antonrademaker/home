namespace HomeEnergyDashboard.Core.Contracts;

public enum EnergyRole
{
    SolarProductionPower,
    SolarProductionForecast,
    GridImportPower,
    GridExportPower,
    VehicleChargingPower,
    VehicleBatteryPercentage,
    ElectricityPriceIntervals,
    SolarForecastRemainingToday,
    SolarForecastTomorrow,
    SolarProductionEnergy,
    SolarForecastSnapshots,
    WeatherForecast
}

public enum MeasurementUnit
{
    Watt,
    Kilowatt,
    WattHour,
    KilowattHour,
    Percent,
    State
}

public enum ForecastQuantity
{
    Power,
    Energy
}

public enum PricingBasis
{
    ApplicableRetail,
    Wholesale,
    MarketPreview,
    Unknown
}

public enum EnergyArea
{
    Prices,
    Solar,
    Grid,
    Vehicle
}

public enum AreaAvailability
{
    Loading,
    Available,
    Stale,
    Unavailable
}
