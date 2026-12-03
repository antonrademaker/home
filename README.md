# Home energy dashboard

A read-only ASP.NET Core and Blazor dashboard foundation. The default development mode uses synthetic data and does not contact Home Assistant.

## Requirements

- .NET SDK 11.0.100 or a later .NET 11 feature-band SDK.

## Run locally

From the repository root:

```powershell
$env:Energy__Mode = 'Synthetic'
dotnet run --project src/HomeEnergyDashboard.Web
Remove-Item Env:Energy__Mode
```

The explicit mode prevents local configuration overrides from selecting Home Assistant while testing. Synthetic mode does not contact Home Assistant or require credentials or entity IDs. The synthetic scenarios are `Normal`, `NegativePrices`, `Missing`, `Stale`, `Charging`, and `Outage`.

To select a scenario for one local process in PowerShell:

```powershell
$env:Energy__Scenario = 'NegativePrices'
dotnet run --project src/HomeEnergyDashboard.Web
Remove-Item Env:Energy__Scenario
```

The read-only API is available at `GET /api/dashboard`. `GET /health/live` reports process liveness, while `GET /health/sources` reports each data area's availability independently.

## Dashboard

The home page shows current solar, net grid power, and vehicle readings, available solar forecasts, and current/upcoming electricity prices. Positive net grid power means import; negative means export. The price chart defaults to the next 24 hours and offers a current-local-day view; negative prices are blue, while non-negative prices use a continuous absolute color scale. `Energy:Presentation:ExpensivePriceCutoff` sets where the scale reaches purple (default `1.25` in the price data's currency per kWh; must be greater than `1.00`). Selecting a bar reveals that interval's time and price. Missing price ranges are listed with localized dates and times in the configured display time zone, including gaps and unpublished hours. Incomplete publication horizons and stale data are shown explicitly. Period controls and bars are keyboard-operable. On narrow screens the overview reflows into a single column and the chart scrolls within its own region rather than widening the page.

`Energy:Presentation:Locale` defaults to Dutch (`nl-NL`) and controls translated labels, number and currency formatting, and date/time presentation. `Energy:Presentation:TimeZone` controls chart and forecast times. Both are read from runtime configuration and can be changed without rebuilding when the configuration provider supports reload.

### iOS Home Screen and offline access

Open the dashboard in Safari on a supported iPhone or iPad, tap Share, and choose **Add to Home Screen**. Launch the new icon while the server is reachable and allow the page to finish loading to prepare offline resources in the installed app's own storage. A trusted HTTPS origin is required outside local development.

After preparation, opening the installed app without a network or without access to the server shows a disconnected page. Tap **Try again** when the server is reachable. A lost connection in an open dashboard is also reported; displayed readings are no longer live. No dashboard readings are stored for offline use. The first visit cannot work offline, and browser storage eviction may require another online launch. An installed app does not make a private server accessible outside its network.

For a rollback that removes offline support, while the origin is reachable open the browser developer console on the dashboard and run the following. It unregisters this app's worker and removes only its offline caches; it does not clear other origin storage.

```javascript
const scope = new URL(".", document.baseURI).href;
const registration = await navigator.serviceWorker.getRegistration(scope);
if (registration?.scope === scope &&
    registration.active?.scriptURL === new URL("service-worker.js", scope).href) {
    await registration.unregister();
}
const prefix = `home-energy-dashboard-offline:${encodeURIComponent(scope)}:`;
for (const name of await caches.keys()) {
    if (name.startsWith(prefix)) await caches.delete(name);
}
```

Reload after the deployment has stopped registering the worker. If the deployment still registers it, it will be installed again.

## Test and build

```powershell
dotnet test HomeEnergyDashboard.slnx
dotnet build HomeEnergyDashboard.slnx --configuration Release
```

The focused service-worker and reconnect tests also run with Node.js:

```powershell
node --test tests\offline-service-worker.test.cjs tests\reconnect-modal.test.cjs
```

## Container

Build the Linux amd64 image from the repository root and run it with synthetic data:

```powershell
docker build --platform linux/amd64 --tag home-energy-dashboard:local .
docker run --rm -p 8080:8080 -e Energy__Mode=Synthetic -e Energy__Scenario=Normal home-energy-dashboard:local
```

Open `http://localhost:8080`. Change the synthetic scenario at runtime without rebuilding the image. Runtime settings use the `Energy__` environment-variable prefix; provide household settings through private runtime configuration and credentials through a secret manager, not build arguments or image files. Real-data mode requires the runtime settings described below.

## Runtime configuration

Non-secret settings are bound from the `Energy` configuration section and can be supplied by an external configuration source. Synthetic mode is the committed default. The `Energy:Presentation:Locale`, `Energy:Presentation:TimeZone`, `Energy:Presentation:ExpensivePriceCutoff`, and `Energy:Polling:*Seconds` settings are generic examples, not household values.

Real-data mode is intentionally gated. Do not enable it until the provider integrations, semantic roles, and price basis have been verified. It requires a runtime Home Assistant base URL and token, plus explicit provider-coverage confirmation. Supply the token from a secret manager or deployment secret; never put it in source, a public manifest, frontend assets, or a container build argument. Entity mappings belong in private runtime configuration; an unmapped role is reported unavailable.

The current Home Assistant adapter reads configured numeric sensor states for `SolarProductionPower`, `GridImportPower`, `GridExportPower`, `VehicleChargingPower`, and `VehicleBatteryPercentage` (power units `W`/`kW`, battery unit `%`). It can also read provider-published price intervals, preserving interval boundaries and converting timestamps to UTC. Keep supplier, account, tariff, and entity-mapping details in private runtime configuration. The runtime `Energy:PricingBasis` setting is preserved on each interval; configure `ApplicableRetail` only after confirming the values match the active contract. Real-data mode stays gated until provider coverage and price basis are verified.

### Solar forecast and comparison

The solar panel offers today/tomorrow views with hourly forecast energy, actual energy for completed hours, a fixed day-ahead baseline when available, and optional hourly weather. Selecting an hour shows its readings, temperature and cloud coverage. Daily summaries use the same cards as the overview for remaining generation today and tomorrow's generation. The expandable comparison table appears only when completed-day baseline history is available, without explanatory placeholder text. Weather attribution is preserved in the dashboard footer.

Configure these inputs privately:

| Runtime setting | Meaning |
|---|---|
| `Energy:Solar:ForecastEntryId` | Home Assistant Forecast.Solar integration entry ID |
| `Energy:Solar:RefreshSeconds` | Forecast/weather/statistics cache interval, default `900`, supported `60`–`3600` |
| `Energy:Solar:HistoryDays` | Comparison lookback, default `30`, supported `1`–`90`; the archive must retain at least this much history |
| `Energy:EntityMappings:SolarForecastRemainingToday` | Remaining-today energy sensor, in Wh/kWh/MWh |
| `Energy:EntityMappings:SolarForecastTomorrow` | Tomorrow's energy sensor, in Wh/kWh/MWh |
| `Energy:EntityMappings:SolarProductionEnergy` | Actual production energy statistic ID, not grid export |
| `Energy:EntityMappings:SolarForecastSnapshots` | Restored HA sensor holding the fixed forecast archive |
| `Energy:EntityMappings:WeatherForecast` | Weather entity supporting hourly forecasts |

The adapter calls only the data-returning `forecast_solar.get_forecast`, `weather.get_forecasts`, and `recorder.get_statistics` actions. Forecast.Solar returns cached hourly `wh_period` energy, converted to kWh; it does not force provider refreshes. Weather temperatures are normalized to Celsius. Actual energy uses HA's hourly `change` statistics with requested kWh conversion, so HA handles cumulative-meter resets. Missing statistics and incomplete hours are never substituted with zero. The Recorder statistics action requires administrator privileges in the currently supported HA API; the application does not grant privileges and shows this data as unavailable when access is denied.

[The example HA template](deploy/home-assistant/solar_forecast_archive.yaml) captures the next local day's forecast on a configurable local schedule. Replace its entry ID and capture time in private deployment configuration; the HA time zone must match the dashboard's display time zone. Install it through an existing `template: !include_dir_merge_list` include, validate with `ha core check`, then reload templates. Do not copy real values into the public example.

The trigger-based sensor restores its state/attributes on HA restart and keeps a compact rolling archive containing 30 days of target dates plus the current/next day. Each snapshot stores `date`, `captured_at`, `start_utc`, and a `wh` array with one slot per actual hour (23/24/25 around daylight-saving changes); null means the provider supplied no estimate for that hour. Existing target-date captures are not overwritten. The archive is held in the latest restored sensor attributes, independent of global Recorder state-history retention; no global retention change or application database is needed. Include the HA configuration, restored state, and Recorder database in private backups and verify recovery. The first scheduled capture and restart recovery still need operational verification after installation; a template reload is not proof of either.

Historical accuracy compares the fixed forecast's daily total with a complete local day's actual energy. Positive differences mean more generation than predicted; percentage differences are relative to the forecast and omitted when its total is zero. Mean absolute daily error and signed bias use only complete actual days. The current day's hourly graph separately labels the latest forecast and fixed baseline. No historical forecast is backfilled from a later revision, and forecasts retrieved from HA do not claim a provider generation timestamp when one is not supplied. Collect several weeks of evidence before manually adjusting panel capacity, orientation, tilt, inverter limits or shading; no automatic calibration is applied.

## Deployment boundary

The application serves HTTP inside the cluster; terminate TLS at the ingress. Interactive Server rendering requires WebSocket support through the ingress. Keep runtime configuration and credentials outside the image, and publish an image only after the repository's image privacy gate has passed.
