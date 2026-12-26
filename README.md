# Home energy dashboard

A read-only ASP.NET Core and Blazor dashboard foundation. The default development mode uses synthetic data and does not contact Home Assistant.

## Requirements

- .NET SDK 11.0.101 or a later .NET 11 feature-band SDK.

## Run locally

From the repository root:

```powershell
$env:Energy__Mode = 'Synthetic'
dotnet run --project src/HomeEnergyDashboard.Web
Remove-Item Env:Energy__Mode
```

The explicit mode prevents local configuration overrides from selecting Home Assistant while testing. Synthetic mode does not contact Home Assistant or require credentials or entity IDs. The synthetic scenarios are `Normal`, `NegativePrices`, `Missing`, `Stale`, `Charging`, `Outage`, and `Exporting`.

To select a scenario for one local process in PowerShell:

```powershell
$env:Energy__Scenario = 'NegativePrices'
dotnet run --project src/HomeEnergyDashboard.Web
Remove-Item Env:Energy__Scenario
```

The read-only API is available at `GET /api/dashboard`. `GET /health/live` reports process liveness, while `GET /health/sources` reports each data area's availability independently.

## Dashboard

The home page groups the latest readings under an explicit heading. Tap, click, or use the keyboard to expand the solar, grid, and current-price cards for details. Solar generation uses a blue line; the grid card uses the current electricity-price colour and is labelled import or export according to the measured direction. Positive net grid power means import; negative means export, not total household consumption or export earnings. The vehicle section includes range, actual climate-control activity, and a 24-hour battery chart. Current weather shows outside temperature, rain intensity, their 24-hour trends, and read-only window-opening advice from Home Assistant.

The price chart defaults to the next 24 hours and offers a current-local-day view; negative prices are blue, while non-negative prices use a continuous absolute color scale. `Energy:Presentation:ExpensivePriceCutoff` sets where the scale reaches purple (default `1.25` in the price data's currency per kWh; must be greater than `1.00`). Selecting a bar reveals that interval's time and price. Missing price ranges are listed with localized dates and times in the configured display time zone, including gaps and unpublished hours. Incomplete publication horizons and stale data are shown explicitly. Period controls and bars are keyboard-operable. On narrow screens the overview reflows into a single column and the chart scrolls within its own region rather than widening the page.

`Energy:Presentation:Locale` defaults to Dutch (`nl-NL`) and controls translated labels, number and currency formatting, and date/time presentation. `Energy:Presentation:TimeZone` controls chart and forecast times. Both are read from runtime configuration and can be changed without rebuilding when the configuration provider supports reload.

### Weather-data credits

Depending on the configured Home Assistant integrations, weather data may come from [MET Norway](https://api.met.no/), [KNMI](https://dataplatform.knmi.nl/), or [Open-Meteo](https://open-meteo.com/). Credit the provider whenever its data is used. For Open-Meteo, use “Weather data by Open-Meteo.com” linked to [Open-Meteo](https://open-meteo.com/); also follow the [MET Norway crediting policy](https://www.met.no/en/free-meteorological-data/Licensing-and-crediting), [KNMI open-data terms](https://www.knmidata.nl/open-data), and [Open-Meteo licence](https://open-meteo.com/en/licence) ([terms](https://open-meteo.com/en/terms)). The dashboard converts temperatures to Celsius when needed. Other providers may have different attribution or licensing requirements.

### iOS Home Screen and offline access

Open the dashboard in Safari on a supported iPhone or iPad, tap Share, and choose **Add to Home Screen**. Launch the new icon while the server is reachable and allow the page to finish loading to prepare offline resources in the installed app's own storage. A trusted HTTPS origin is required outside local development.

The suggested Home Screen name is **Thuis**. Existing installed shortcuts may retain their original name until renamed or reinstalled.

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
node --test tests\offline-service-worker.test.cjs tests\reconnect-modal.test.cjs tests\chart-scroll.test.cjs
```

The experimental SPDX 2.3 normalizer can be tested using Python and the official
SPDX 2.3 JSON schema. It validates the schema's pinned SHA-256 digest and fails
when it encounters metadata it cannot safely normalize. It removes recognized
personal contributors. Standalone local source paths are removed only when a
separate remote download location remains; ambiguous provenance blocks normalization.
Standalone SBOM normalization rejects source paths embedded in prose. OCI
normalization can retain recognized image paths when each names a regular file
in a digest-verified image layer; other ambiguous provenance blocks normalization.

```powershell
python -m venv "$env:TEMP\home-energy-spdx-venv"
$python = "$env:TEMP\home-energy-spdx-venv\Scripts\python.exe"
& $python -m pip install -r scripts\privacy\requirements.txt
curl.exe -fsSL https://raw.githubusercontent.com/spdx/spdx-spec/v2.3/schemas/spdx-schema.json -o "$env:TEMP\spdx-schema.json"
$env:SPDX_SCHEMA_PATH = "$env:TEMP\spdx-schema.json"
$env:BETTERLEAKS_TEST_IMAGE = "ghcr.io/betterleaks/betterleaks@sha256:3ed325d48423f229c09338dc9ffc6ab6c2c5606d13bb1a67400aef44da3683e4"
docker pull $env:BETTERLEAKS_TEST_IMAGE
& $python -m unittest discover -s tests -p 'test_*.py'
& $python scripts\privacy\normalize_spdx.py --source synthetic-spdx.json --schema $env:SPDX_SCHEMA_PATH --output normalized-spdx.json
& $python scripts\privacy\normalize_oci.py --source synthetic-candidate.tar --schema $env:SPDX_SCHEMA_PATH --output normalized-candidate.tar
Remove-Item Env:SPDX_SCHEMA_PATH, Env:BETTERLEAKS_TEST_IMAGE
Remove-Variable python
```

The output path must not already exist. The OCI normalizer accepts an OCI archive
with one Linux amd64 image and its bundled SPDX and provenance attestations.
The candidate workflows explicitly request OCI artifact attestations and SLSA v1
provenance rather than relying on BuildKit driver defaults.
They use minimal provenance to avoid retaining path-bearing build execution
details; the gate still inspects all emitted provenance.
Attestations may use in-toto Statement v0.1 or v1; the provenance predicate
must use SLSA v1.
The scanner tests use synthetic data and disable container networking. They are
skipped when `BETTERLEAKS_TEST_IMAGE` is unset. The integrated gate test also
requires `SPDX_SCHEMA_PATH`.
The [reviewed SBOM findings](scripts/privacy/reviewed_sbom_findings.json) are
limited to exact scanner matches in specific CPE references. Scanner
configuration uses consistent UTF-8 bytes across platforms so reviewed rule
hashes remain stable. The integrated
privacy gate normalizes and schema-validates the SBOM, verifies the source and
normalized inventories, reviews the build-input boundary, inspects the image
configuration/history/layers and bundled metadata, and runs Betterleaks with
network access disabled. It rejects incomplete scans, unexpected diagnostics,
unknown findings, and unreviewed build-boundary changes without printing matches.
When updating the runtime base, verify the scanner workaround for
`System.Formats.Tar.dll` against the new base. The workaround applies only to
the exact trusted base layer and file path; the extracted assembly is still
scanned separately.
The scanner tests compare the production scanner's rule hashes with the reviewed
baseline using both supported scanner configurations; they do not approve new
findings.
Only after all checks pass does it create a normalized OCI archive and safe
digest evidence. The archive must contain one Linux amd64 image and its bundled
SPDX and provenance attestations; unsupported or additional metadata blocks.

Run the gate with a candidate OCI archive, the pinned SPDX schema, and raw
manifest/config JSON for the runtime base. For a multi-platform base, also pass
the raw index referenced by the Dockerfile as `--base-reference`; the gate
verifies its digest and the selected Linux/amd64 manifest's digest and size.
For a directly pinned manifest, `--base-reference` is optional. The config must
match that manifest. `--dockerfile` must resolve to the Dockerfile under
`--repo-root`, so the inspected base and recorded build boundary agree. Keep the
outputs in a private temporary directory on one filesystem; neither output may
already exist. The
[candidate gate helper](scripts/privacy/gate_candidate.sh) shows how the
workflows obtain the unmodified reference and platform metadata with Skopeo.

```powershell
docker pull ghcr.io/betterleaks/betterleaks@sha256:3ed325d48423f229c09338dc9ffc6ab6c2c5606d13bb1a67400aef44da3683e4
& "$env:TEMP\home-energy-spdx-venv\Scripts\python.exe" scripts\privacy\privacy_gate.py `
  --source "$env:TEMP\candidate.oci.tar" `
  --schema "$env:TEMP\spdx-schema.json" `
  --dockerfile Dockerfile `
  --base-reference "$env:TEMP\runtime-base-reference.json" `
  --base-manifest "$env:TEMP\runtime-base-manifest.json" `
  --base-config "$env:TEMP\runtime-base-config.json" `
  --repo-root . `
  --output "$env:TEMP\normalized-candidate.oci.tar" `
  --evidence "$env:TEMP\privacy-evidence.json" `
  --runtime docker
```

The evidence binds the source and normalized archive digests, OCI index,
normalized SBOM, every referenced artifact digest, scanner version/results, and
reviewed build-input hashes. On failure, publication is blocked and outputs are
not created. Fixed stage and failure-category messages provide context without
printing matches, raw scanner reports, metadata values, or local paths;
unclassified validation errors receive a generic message. Investigate findings
privately, remove the source of any leak, rebuild, and rerun. The accepted
archive from the [production candidate-only rehearsal](https://github.com/antonrademaker/home/actions/runs/47496406993)
was promoted under two synthetic tags through an isolated private registry.
Both tags resolved to the inspected index, and all 17 referenced artifact
digests matched after a round-trip. The accepted runtime also contains the
project's MIT notice. The first public release is described under
[Versioned releases](#versioned-releases).

The [build-input baseline](scripts/privacy/reviewed_build_inputs.json) detects
changes to the reviewed Dockerfile structure and allowlist. Pinned version tags
and digests may change for the already-reviewed base image names; changes to
image names, stages, build instructions, or the allowlist require review and a
new baseline. The evidence records both the reviewed template hash and the
line-ending-normalized hash of the actual Dockerfile. Matching hashes do not
replace a privacy review, and unknown scanner findings still block the gate.
After reviewing a boundary change, calculate the replacement fingerprints
without automatically updating the baseline:

```powershell
$python = "$env:TEMP\home-energy-spdx-venv\Scripts\python.exe"
@'
import hashlib
from pathlib import Path
import sys
sys.path.insert(0, str(Path("scripts", "privacy")))
from base_images import normalized_dockerfile

ignore = Path(".dockerignore").read_bytes().replace(b"\r\n", b"\n")
dockerfile = Path("Dockerfile").read_text(encoding="utf-8")
print("dockerignore_sha256:", hashlib.sha256(ignore).hexdigest())
print("dockerfile_template_sha256:", hashlib.sha256(normalized_dockerfile(dockerfile).encode("utf-8")).hexdigest())
'@ | & $python -
Remove-Variable python
```

Keep generated SBOMs, candidate archives, and evidence in private temporary
storage.

## Versioned releases

The [release workflow](.github/workflows/release.yml) accepts Git tags in the
`vMAJOR.MINOR.PATCH` format, without leading zeroes (for example, `v1.2.3`).
For each tag it reruns the .NET, browser, and privacy-tool tests; builds a
Linux/amd64 OCI candidate with provenance and an SBOM; and runs the privacy
gate. Pull-request CI has no registry write permission. The release workflow
keeps validation and publication in separate jobs, and the publication job
can consume only the candidate archive and digest evidence produced by the
successful gate. Every pull request reviews the build boundary, checks the
scanner baseline, and builds and inspects a candidate without publishing or
uploading it.

Use **Run workflow** (`workflow_dispatch`) for a candidate-only rehearsal from
the selected branch. It runs the same validation, build, and privacy gate but
cannot publish—even if the public-release setting is enabled. Select
**upload_candidate** to keep the accepted archive and evidence as a one-day
artifact for a publication rehearsal; otherwise nothing is uploaded, which
avoids Actions storage. Tag pushes upload the candidate only when publication
is enabled. Only a version-tag push can make the publication job eligible.

Publication requires the repository Actions variable `PUBLIC_RELEASES_ENABLED`
to be `true`; set it to any other value to stop tag pushes from publishing. The
publish job uses the workflow's `GITHUB_TOKEN` with `packages: write`; no
personal access token is needed. The package must be public: the workflow
verifies anonymous access and checks that the version and full source-revision
tags resolve to the inspected OCI index digest. It also copies the public index
back and verifies that the referenced artifacts round-trip. No `latest` tag is
published. The validated release tag is compiled into the image and displayed
in the dashboard; candidate-only and local image builds show `development`.

The first public release, [`v0.1.0`](https://github.com/antonrademaker/home/actions/runs/47501657297),
passed these checks. An independent anonymous check confirmed that both tags
resolve to the inspected index and that all 17 referenced artifacts, including
the normalized SBOM, are intact.

Released tags are `vMAJOR.MINOR.PATCH` and `sha-<full-commit-sha>`. Deploy by
immutable index digest, not by a mutable tag:

```text
ghcr.io/antonrademaker/home-energy-dashboard@sha256:<inspected-index-digest>
```

For `v0.1.0`, the inspected index digest is
`sha256:6e45804d20a2835216f49ff491a9ee0a2bde2b7bbec2fbd49e59ba5c2229624c`.

For rollback, redeploy the previous known-good digest. Do not rebuild an older
release or move a release tag to recover from a bad deployment.

## Container

Build the Linux amd64 image from the repository root and run it with synthetic data:

```powershell
docker build --platform linux/amd64 --tag home-energy-dashboard:local .
docker run --rm -p 8080:8080 -e Energy__Mode=Synthetic -e Energy__Scenario=Normal home-energy-dashboard:local
```

Open `http://localhost:8080`. Change the synthetic scenario at runtime without rebuilding the image. The image includes the required MIT notice at `/app/LICENSE`. Runtime settings use the `Energy__` environment-variable prefix; provide household settings through private runtime configuration and credentials through a secret manager, not build arguments or image files. On Kubernetes, use private ConfigMaps or mounted configuration for household settings and Kubernetes Secrets for credentials. Real-data mode requires the runtime settings described below.

## Runtime configuration

Non-secret settings are bound from the `Energy` configuration section and can be supplied by an external configuration source. Synthetic mode is the committed default. The `Energy:Presentation:Locale`, `Energy:Presentation:TimeZone`, `Energy:Presentation:ExpensivePriceCutoff`, and `Energy:Polling:*Seconds` settings are generic examples, not household values.

The status section shows the source of each available area. Optionally set
`Energy:Presentation:SourceNames:Prices`, `Solar`, `Grid`, `Vehicle`, or
`Weather` to the actual provider names in private runtime configuration.
Otherwise the adapter's source name is shown. Stale, loading, and unavailable
states remain visible instead of a source name.

Real-data mode is intentionally gated. Do not enable it until the provider integrations, semantic roles, and price basis have been verified. It requires a runtime Home Assistant base URL and token, plus explicit provider-coverage confirmation. Supply the token from a secret manager or deployment secret; never put it in source, a public manifest, frontend assets, or a container build argument. Entity mappings belong in private runtime configuration; an unmapped role is reported unavailable.

The current Home Assistant adapter reads configured numeric sensor states for `SolarProductionPower`, `GridImportPower`, `GridExportPower`, `VehicleChargingPower`, and `VehicleBatteryPercentage` (power units `W`/`kW`, battery unit `%`). It can also read provider-published price intervals, preserving interval boundaries and converting timestamps to UTC. Keep supplier, account, tariff, and entity-mapping details in private runtime configuration. The runtime `Energy:PricingBasis` setting is preserved on each interval; configure `ApplicableRetail` only after confirming the values match the active contract. Real-data mode stays gated until provider coverage and price basis are verified.

Optionally map `Energy:EntityMappings:GridNetPower` to a single sensor reporting signed net grid power in `W` or `kW`, where positive means import and negative means export (for example a meter's net power sensor or Home Assistant's Energy grid power helper). When mapped, the grid card value and last-hour grid history use only this sensor instead of subtracting separately updated import and export sensors, which can briefly misalign. If the mapped net sensor is unavailable or stale, the grid net value is shown as such rather than falling back to import minus export. Prefer a value computed from one meter telegram, and map native meter sensors rather than lagging template helpers where possible.

To colour current and historical grid export by compensation, optionally map `Energy:EntityMappings:GridExportPriceIntervals` to a separate Home Assistant sensor exposing a `prices` attribute with `from`, `till`, and numeric `price` fields in EUR/kWh. Include intervals covering the last hour to colour historical export. A positive rate is green, zero is amber, and a negative rate is red; missing compensation is neutral and never falls back to the purchase price. Import retains purchase-price colouring.

Map grid import and export to separate, non-negative directional power readings, not cumulative energy registers or a single signed reading. Net grid power is import minus export; negative means net export. The grid and solar readings are polled independently and may describe different times. Export can exceed solar production, for example when a battery discharges. The dashboard does not infer household consumption from these readings.

The solar-production and net-power cards show line-only mini-charts for the last hour, available without waiting for a browser session to collect readings. The adapter reads only the mapped power entities through HA's read-only REST history API, normalizes W/kW, and combines import/export states chronologically into signed net power. The charts show 60 one-minute buckets. Because Home Assistant records only state changes, each reading is held until the next change, and the state at the window start seeds the first minute; each bucket is the time-weighted average power over its minute, up to the current time for the running minute. Unknown or unavailable periods and time before the first known reading are excluded from the average, and a minute without any known value remains a gap rather than showing 0 W. A failed history request is reported separately and does not change current-reading availability. No history database, credentials, or unrelated entity attributes are exposed to the browser.

The overview cards expand on tap or click to show a detailed chart of the same readings with times, plus a table of values. Home Assistant stores history timestamps in microseconds, so history requests use microsecond precision to keep the initial boundary state inside the requested period.

The solar-production card includes the upcoming solar forecast peak; the current-price card includes the cheapest known continuous two-hour window. Compact icon-led tables show the time range and value, with descriptive accessible labels and tooltips. Incomplete or stale outlook data is labelled next to these values. The separate power-flow tile is temporarily hidden because the net-grid card already indicates import or export.

### Energy today

The optional "Energy today" section shows today's hourly energy as stacked bars: energy from the grid, solar energy used directly (solar production minus export, when `SolarProductionEnergy` is mapped), and exported energy below the axis. Totals appear above the chart; select an hour to inspect its readings or expand the table for all values. Import bars use the time-weighted purchase price when the configured intervals cover the full hour; otherwise they use the import legend colour and the price is marked unavailable. The export bars use a distinct blue matching the legend and selected-hour details. These colours do not show actual costs or export earnings. An incomplete solar total is marked unavailable. Configure the cumulative grid meters, for example the separate tariff registers of a smart meter:

| Runtime setting | Meaning |
|---|---|
| `Energy:EnergyUsage:ImportEntities` | Up to 10 cumulative energy statistic IDs for grid import (`Energy__EnergyUsage__ImportEntities__0`, …); required to show the section |
| `Energy:EnergyUsage:ExportEntities` | Up to 10 cumulative energy statistic IDs for grid export; optional |

The adapter reads hourly `change` statistics since local midnight with one `recorder/statistics_during_period` call, cached for five minutes. An hour appears only when every configured import and export meter reports it; missing statistics are not substituted with zero. A failure shows the section as unavailable without hiding live grid readings.

Optional current-weather and vehicle mappings:

| `Energy:EntityMappings` role | Expected source |
| --- | --- |
| `VehicleRange` | Estimated electric range sensor in `km` |
| `VehicleClimateActive` | Climate entity with `hvac_action`; active heating/cooling/drying/fan/preheating versus idle/off. A configured mode alone does not imply activity. |
| `OutsideTemperature` | Outside-temperature sensor in `°C`, including an HA-derived average |
| `RainRate` | Current rain-intensity sensor in `mm/h`, not an accumulated rain total |
| `OpenWindowsForCooling` | HA binary sensor (`on` = recommended, `off` = not recommended); the dashboard issues no window/device commands. The card is labelled as calculated. Home Assistant does not expose template conditions to read-only users, so set the optional `Energy:Presentation:CoolingAdviceExplanation` to describe your rule; otherwise a generic explanation is shown. List up to 10 entity IDs in the optional `Energy:CoolingAdviceInputs` array (for example `Energy__CoolingAdviceInputs__0`) to show their current values, friendly names, and units with the explanation. |

Battery percentage, temperature, and rain charts query only their mapped entities over the last 24 hours through the read-only history API. Results are cached for five minutes, dense numeric observations are reduced to five-minute samples while availability transitions are retained, and missing states break the line. Battery and rain use step lines; chart times use the configured display timezone. Recorder inclusion/retention determines available history; a failed history request does not hide the current reading. Weather polls independently via `Energy:Polling:WeatherSeconds` (default `30`, supported `1`–`3600`). Optional reading failures are isolated and explicitly shown as unavailable.

On narrow screens, price summaries use two columns with the next block's start time and the cheapest known block's start/end times. Price bars are half their desktop width and both charts use tighter left margins. The solar chart opens at the current hour, follows hour/day changes and viewport resizing, and preserves manual scrolling between updates; tomorrow starts at midnight.

### Solar forecast and comparison

The solar panel offers today/tomorrow views with hourly forecast energy, actual energy for completed hours, a fixed day-ahead baseline when available, and optional hourly weather. Selecting an hour shows its readings and available temperature and cloud coverage. Daily summaries use the same cards as the overview for remaining generation today and tomorrow's generation. The expandable comparison table appears only when completed-day baseline history is available, without explanatory placeholder text.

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
| `Energy:EntityMappings:WeatherForecast` | Weather entity supplying hourly temperature and condition forecasts |
| `Energy:Solar:WeatherAttribution:Name` | Optional name of the primary weather forecast provider |
| `Energy:Solar:WeatherAttribution:Url` | Public HTTPS link to the primary provider |
| `Energy:Solar:WeatherAttribution:LicenseUrl` | Public HTTPS link to the primary data licence |
| `Energy:EntityMappings:WeatherCloudForecast` | Optional second weather entity supplying hourly cloud coverage; only fills cloud values missing from `WeatherForecast` |
| `Energy:Solar:CloudAttribution:Name` | Name of the optional cloud forecast provider |
| `Energy:Solar:CloudAttribution:Url` | Public HTTPS link to that provider |
| `Energy:Solar:CloudAttribution:LicenseUrl` | Public HTTPS link to the data licence |

The adapter reads states over REST and calls only the data-returning `forecast_solar.get_forecast` action. It reads hourly weather with the websocket `weather/subscribe_forecast` command and closes the connection after the first forecast, and it reads statistics with `recorder/statistics_during_period`. Home Assistant authorizes both websocket commands for read-only users; the equivalent `weather.get_forecasts` and `recorder.get_statistics` actions require entity-control and administrator rights respectively. Forecast.Solar returns cached hourly `wh_period` energy, converted to kWh; it does not force provider refreshes. Weather temperatures are normalized to Celsius. Configure all three primary weather-attribution settings when the provider requires credit; the provider, licence link, and indication of adjustments appear beside the forecast and in the status section. When any primary attribution setting is supplied but incomplete or invalid, the weather forecast is withheld and a warning is shown; solar data remains visible. Existing configurations with no primary attribution settings continue to show weather, and the operator is responsible for meeting the provider's terms.

An optional second weather entity can fill missing hourly cloud-coverage values; all other forecast fields stay with the primary weather entity. The three cloud-attribution settings are required when this overlay is used. Configure public HTTPS links; URLs containing credentials, query strings, or fragments are rejected. Missing or invalid attribution disables only the overlay and displays a warning. The provider, licence link, and indication that data was combined appear beside the forecast and in the status section whenever the overlay contributes data. A Home Assistant Open-Meteo entity can provide this overlay, although its default model is selected automatically and is not guaranteed to be KNMI; follow its [attribution and licence requirements](https://open-meteo.com/en/licence) when configuring it. Actual energy uses HA's hourly `change` statistics with requested kWh conversion, so HA handles cumulative-meter resets. Missing statistics and incomplete hours are never substituted with zero.

Use a token from a dedicated Home Assistant user in the built-in `system-read-only` group, restricted to local network login. Home Assistant tokens carry the full rights of their user, so do not use a token belonging to an administrator. The group is not selectable in the HA UI. Create the user with the administrator websocket command `config/auth/create` (`group_ids: ["system-read-only"]`, `local_only: true`) and add login credentials. Then log in as that user and create its long-lived token. Such a user can read states and the commands above but cannot control devices, write states, or call administrator actions.

[The example HA template](deploy/home-assistant/solar_forecast_archive.yaml) captures the next local day's forecast on a configurable local schedule. Replace its entry ID and capture time in private deployment configuration; the HA time zone must match the dashboard's display time zone. Install it through an existing `template: !include_dir_merge_list` include, validate with `ha core check`, then reload templates. Do not copy real values into the public example.

The trigger-based sensor restores its state/attributes on HA restart and keeps a compact rolling archive containing 30 days of target dates plus the current/next day. Each snapshot stores `date`, `captured_at`, `start_utc`, and a `wh` array with one slot per actual hour (23/24/25 around daylight-saving changes); null means the provider supplied no estimate for that hour. Existing target-date captures are not overwritten. The archive is held in the latest restored sensor attributes, independent of global Recorder state-history retention; no global retention change or application database is needed. Include the HA configuration, restored state, and Recorder database in private backups and verify recovery. The first scheduled capture and restart recovery still need operational verification after installation; a template reload is not proof of either.

Historical accuracy compares the fixed forecast's daily total with a complete local day's actual energy. Positive differences mean more generation than predicted; percentage differences are relative to the forecast and omitted when its total is zero. Mean absolute daily error and signed bias use only complete actual days. The current day's hourly graph separately labels the latest forecast and fixed baseline. No historical forecast is backfilled from a later revision, and forecasts retrieved from HA do not claim a provider generation timestamp when one is not supplied. Collect several weeks of evidence before manually adjusting panel capacity, orientation, tilt, inverter limits or shading; no automatic calibration is applied.

## Optional telemetry

The dashboard keeps console logging and does not send telemetry unless
`OTEL_EXPORTER_OTLP_ENDPOINT` is configured at runtime. For example, add these
non-secret settings to a **private** runtime ConfigMap and restart the app:

```yaml
OTEL_EXPORTER_OTLP_ENDPOINT: http://otel-collector.observability.svc.cluster.local:4318
OTEL_EXPORTER_OTLP_PROTOCOL: http/protobuf
OTEL_SERVICE_NAME: home-energy-dashboard
```

Use a trusted internal receiver only. `http/protobuf` is the default; `grpc`
is also supported. If the receiver requires authorization headers, supply
`OTEL_EXPORTER_OTLP_HEADERS` from a Kubernetes Secret, not a ConfigMap.
Remove the endpoint and restart to stop exporting. An unreachable receiver
does not change application or data-source health.

Telemetry includes poll outcomes, duration and last-success age, reviewed
request and upstream spans, and .NET runtime metrics. Only reviewed internal
log bodies can include sanitized dashboard and Home Assistant URLs. Those
bodies can retain household hosts and Home Assistant entity IDs, so keep
access and retention private. URL user-info, queries, fragments, credentials,
provider payloads, and household readings are not exported. The app does not
forward raw framework logs to OTLP.

### Local Aspire workflow

Use the repository's .NET 11 SDK and the [Aspire CLI](https://aspire.dev/get-started/install-cli/)
17.0.2 or later. No container runtime, Home Assistant connection, or secrets
are needed for the synthetic run. Stop any standalone run of the Web project
first so it does not lock the build output.

```sh
aspire start
aspire wait dashboard
aspire otel logs dashboard
aspire otel traces dashboard
```

Open the local Aspire dashboard URL printed by `aspire start`. Under **Metrics**,
the `HomeEnergyDashboard` meter exposes poll count, duration, and data age.
Local telemetry is disposable; `aspire stop` shuts down the environment.

To opt into real data, configure the [AppHost](src/HomeEnergyDashboard.AppHost/)
user secrets with the `Energy` settings described in [Runtime configuration](#runtime-configuration).
Use the IDE's **Manage User Secrets** command, not tracked files. In particular,
set `Energy:HomeAssistant:BaseUrl` and `Energy:HomeAssistant:Token`; the AppHost
passes them as secret parameters. Keep the real-data dashboard and its
telemetry private. Restart without the flag below to return to synthetic mode.

```sh
aspire start -- --Local:UseHomeAssistant=true
```

The AppHost and local Aspire state are not inputs to the application image.

## Deployment boundary

The application serves HTTP inside the cluster; terminate TLS at the ingress. Interactive Server rendering requires WebSocket support through the ingress. Keep runtime configuration and credentials outside the image, and publish an image only after the repository's image privacy gate has passed.
