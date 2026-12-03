# Tasks

## 1. Application foundation

- [x] 1.1 Select a supported .NET runtime and Blazor render mode after checking deployment support and the shared-UI/API boundary; record the choice and verify a clean solution build.
- [x] 1.2 Scaffold the ASP.NET Core host, explicit data API, Blazor web UI, and shared domain/UI boundaries; verify the application starts from a clean checkout.
- [x] 1.3 Add external runtime configuration binding and real-data startup validation, keeping credentials in the runtime secret source; verify missing/invalid settings fail safely and alternate settings work without rebuilding.
- [x] 1.4 Document local startup, configuration inputs, and synthetic-mode usage with placeholders only; verify the documented fresh-checkout command runs without credentials or network access.

## 2. Energy data and source boundaries

- [x] 2.1 Define typed semantic roles and normalized measurement, forecast, and price-interval contracts; add focused tests for units, UTC interval boundaries, pricing basis, missing values versus zero, and source/retrieval timestamps.
- [x] 2.2 Implement runtime-configured role-to-entity mappings with explicit unavailable results for missing mappings; verify mappings are not embedded in source defaults or frontend assets.
- [x] 2.3 Implement a synthetic source through the same normalized source boundary, including normal, negative-price, missing, stale, charging, and outage scenarios; verify it requires no Home Assistant access.
- [x] 2.4 Implement the server-side Home Assistant read adapter for configured, allowlisted roles, with validated parsing, request timeouts, and bounded retries; verify adapter tests use synthetic responses and expose no credentials or device-control operations.
- [x] 2.5 Add configurable polling, per-area in-memory caching, and independent degraded states; verify stale age is reported, unchanged values do not imply freshness, and one failed area does not suppress other data.
- [x] 2.6 Verify provider role and price-source coverage before enabling real data; document unavailable roles and preserve the source pricing basis rather than presenting an unverified price as applicable.

## 3. Dashboard behavior

- [x] 3.1 Implement the overview for current/upcoming prices, solar, grid flow, and available vehicle readings using normalized API data; add component tests for units, forecast-versus-measurement labels, and unavailable versus zero.
- [x] 3.2 Implement the current-day and rolling 24-hour price chart; test exact interval boundaries, gaps, negative prices, incomplete horizons, daylight-saving transitions, and cheapest-interval selection including ties and elapsed intervals.
- [x] 3.3 Add runtime-locale and display-timezone formatting and responsive mobile layouts; verify narrow-viewport usability, operable controls, and readable chart labels.
- [x] 3.4 Add explicit stale/loading/error states and safe operational reporting; verify partial upstream failures remain visible without leaking credentials or unrelated provider payloads in logs or browser responses.

## 4. Integration verification

- [x] 4.1 Run the solution's focused tests and production build using synthetic data with no household credentials or network access; verify the configured application behavior and all three capability specs.
- [x] 4.2 Update the relevant APP/DATA roadmap checkboxes only for acceptance criteria verified by tests or observable behavior, retaining stable IDs and recording safe evidence; verify no household-specific configuration is added to public docs.
