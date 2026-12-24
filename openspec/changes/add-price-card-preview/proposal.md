# Proposal

## Why

The current-price card shows the price now and the cheapest two-hour window, but it does not show how prices change between them. A compact preview, similar in size to the solar production sparkline, makes those changes visible at a glance and gives users a direct route to the full price chart.

## What Changes

- Add a colour-coded, stepped preview of the next 12 hours to the current-price card. Show missing or unpublished intervals as gaps.
- Mark the part of the existing cheapest two-hour window visible in the preview with a bracket. Keep the footer's full time range and average price, even when the window is outside the preview.
- Make the preview a keyboard- and touch-accessible link to the Electricity Prices section. Keep the current reading and its expandable details.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `energy-dashboard`: Add the 12-hour current-price preview, its cheapest-window marker, and direct navigation to the full chart.

## Impact

- Affects the shared dashboard UI, localised text, styling, and component tests.
- No change to tariff calculation, data fetching, API contracts, image runtime settings, or the full price chart's selection rules.
- Local Aspire orchestration only: run the dashboard resource in the `Development` environment, so an unpublished build serves its static assets (CSS) while the launch profile is excluded.
