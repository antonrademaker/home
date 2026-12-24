# Proposal

## Why

Five dashboard chart components each define their own invariant-culture formatter for SVG numbers, and the most recent copy was added by the 12-hour price preview. Sharing one helper keeps coordinate output consistent and gives future charts a single formatter.

## What Changes

- Add one shared SVG number formatter to the shared dashboard UI.
- Replace the private formatters in `CurrentPriceCard`, `EnergyUsageChart`, `SolarForecastPanel`, and `ReadingDisplayValue`, and the inline `ToString("0.##", …)` calls in `PriceChart`, with the shared helper.
- Keep each chart's current precision so the rendered markup is unchanged.
- Add the new source file to the reviewed image build inputs.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

None. This is an internal refactor with no change to dashboard behaviour, so the change opts out of spec deltas.

## Impact

- Affects shared dashboard UI code, image build-input review files (`.dockerignore` and its reviewed hash), and focused component tests.
- No change to rendered output, localisation, data sources, APIs, runtime settings, or image contents other than the new source file.
