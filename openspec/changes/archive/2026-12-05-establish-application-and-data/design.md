# Design

## Context

The repository currently contains planning and OpenSpec files but no application source. The roadmap and implementation plan establish ASP.NET Core, Blazor, a server-side Home Assistant boundary, a future shared UI option, and synthetic development without household access. Repository rules require household configuration and credentials to remain outside source, fixtures, frontend assets, image layers, and public manifests.

See [proposal.md](./proposal.md) and the capability contracts under `specs/`.

## Goals / Non-Goals

**Goals:**
- Keep the dashboard, backend API, and provider adapter separable while shipping one application.
- Use the same normalized data boundary for synthetic and real sources.
- Keep provider-specific parsing and freshness interpretation out of presentation components.
- Make the initial application usable without persistent application storage.

**Non-Goals:**
- Add device control, charging automation, or provider write operations.
- Build a native mobile application or require live Home Assistant access for development.
- Introduce an application database, historical analytics service, or provider-specific assumptions in the domain model.

## Decisions

### One ASP.NET Core host serves the web UI and data API

Use one deployable application with an explicit data API and Blazor UI. Keep Home Assistant calls behind a server-side adapter; the browser receives only the normalized data needed by the dashboard. This reuses one deployment boundary and leaves the API available to a possible future client.

**Alternative considered:** Have the browser call Home Assistant directly. Rejected because it would expose provider credentials and couple client behavior to provider payloads.

### Synthetic and Home Assistant sources implement the same application boundary

Define a source boundary that returns normalized measurements, forecasts, and price intervals. The synthetic implementation is the default when running without real-data configuration; the Home Assistant implementation is enabled only with validated runtime settings. Tests exercise both normal and exceptional synthetic scenarios through the same consumers.

**Alternative considered:** Use test-only fixtures that bypass the source boundary. Rejected because that would not verify startup and UI behavior without household connectivity.

### Normalize at the provider boundary and preserve source meaning

Convert provider payloads into typed domain data before they reach the API or UI. Preserve UTC interval boundaries, units, availability, pricing basis, retrieval time, and source timestamps where available. Unit conversion belongs in normalization; display locale and timezone formatting belong in the presentation layer.

**Alternative considered:** Pass provider JSON through to the UI and normalize there. Rejected because it leaks provider-specific shapes and duplicates interpretation across clients.

### Keep configuration external and separate secrets

Bind non-secret runtime settings and semantic entity mappings from external configuration. Supply credentials through the deployment's secret mechanism. Synthetic defaults must be generic; real-data mode must fail clearly when required configuration is absent. Never include a household mapping or credential in fixtures, source defaults, or frontend assets.

**Alternative considered:** Put entity IDs and credentials in application settings checked into source. Rejected because the public source and image must be reusable and household-neutral.

### Use bounded polling, per-area caching, and no database initially

Poll configured sources using runtime-adjustable intervals, request timeouts, and bounded retries. Cache the latest successful data in memory with its retrieval time; on process restart, report data unavailable until refreshed. Isolate failures by data area so one unavailable source does not suppress other readings.

**Alternative considered:** Add persistent storage for the initial cache. Rejected because the first release has no database requirement and Home Assistant remains the source for applicable history.

### Keep application health distinct from data-source availability

Expose process liveness independently from upstream readiness. An upstream outage is a degraded-data condition, not a reason to create a restart loop. Logs report actionable failures while excluding tokens and full provider responses.

### Use .NET 11 and Interactive Server rendering

Target .NET 11 and pin the SDK baseline in `global.json`. Use Blazor Interactive Server for the web dashboard, with the explicit JSON API remaining the client boundary for a possible future MAUI Blazor Hybrid app. Keep reusable Razor components host-agnostic in a shared library and inject platform-specific data clients through interfaces. The ingress must support WebSockets for Interactive Server circuits; verify this when the ingress is selected. Do not scaffold a MAUI app in this release.

**Alternative considered:** Interactive WebAssembly or Auto. Rejected for the initial dashboard because they add a client runtime and build boundary without a current browser-side execution need.

### Reload non-secret runtime settings atomically by data area

Support reloadable external non-secret settings. Validate a changed settings snapshot before applying it; if a data area's changed configuration is invalid, mark only that area unavailable and report a safe diagnostic rather than silently reverting to defaults. Keep credentials in the runtime secret source and out of reloadable public configuration and browser responses.

## Risks / Trade-offs

- [In-memory cache is lost on restart] → Show loading or unavailable state until the next successful read; do not imply persisted freshness.
- [Provider timestamps may not represent source freshness] → Retain retrieval time separately and never treat unchanged values alone as proof of freshness.
- [A source may provide wholesale or incomplete prices rather than applicable retail prices] → Preserve and display pricing basis; do not label an unverified basis as the user's applicable tariff.
- [Interactive Server requires persistent browser connections] → Keep the initial deployment single-host and verify ingress WebSocket support before deployment.
- [Runtime settings can be misconfigured] → Validate real-data settings at startup and report setting names and safe diagnostic context, never secret values.
- [The provider coverage is not yet verified] → Keep synthetic mode as the default and do not enable real data until required roles and price basis are confirmed.

## Migration Plan

This is a greenfield application; no existing data or service migration is required. Build and verify the complete path in synthetic mode first. Enable real-data mode only after private runtime configuration and entity mappings have been validated. Roll back by deploying the previous application image; there is no application database schema to reverse.

## Open Questions

- Which Home Assistant integration data is available for each semantic role, and which price feed can represent an applicable retail price rather than a market-price preview?
- What polling intervals satisfy provider limits while keeping the overview current?
