# Proposal

## Why

The project has agreed on a server-backed Blazor dashboard and its first energy-data use cases, but no application or source code exists yet. Establishing the runtime, normalized data contracts, and user-facing behavior together gives implementation a testable foundation without coupling the UI to Home Assistant entities or requiring household access during development.

## What Changes

- Establish a runnable ASP.NET Core and Blazor application with a server-side Home Assistant adapter, explicit runtime configuration, and synthetic mode.
- Define provider-independent contracts for measurements, forecasts, and price intervals, including units, availability, timestamps, pricing basis, and source freshness.
- Specify read-only retrieval, refresh, caching, and partial-failure behavior for the initial dashboard.
- Define the mobile-first overview and price chart behavior, with clear unavailable/stale states and localization support.
- Keep household-specific settings and credentials outside source, fixtures, frontend assets, and container defaults; do not add device-control routes.

## Capabilities

### New Capabilities
- `application-runtime`: Runnable web/API foundation, synthetic mode, server-side integration boundary, runtime validation, and safe degraded operation.
- `energy-data`: Configurable semantic mappings and normalized measurement, forecast, and price data contracts.
- `energy-dashboard`: Read-only overview and price-chart behavior for the initial energy dashboard.

### Modified Capabilities

None.

## Impact

- Adds the initial ASP.NET Core/Blazor solution, shared UI and platform abstractions, API contracts, Home Assistant adapter, and synthetic fixtures.
- Defines backend API and runtime-configuration boundaries; browser clients receive only dashboard data and never provider credentials or unrelated provider payloads.
- Adds focused tests for normalization, units, interval boundaries, missing/stale data, partial failures, and synthetic operation.
- Defers render-mode/runtime-version selection and provider-specific tariff behavior to implementation decisions backed by compatibility and integration evidence.
