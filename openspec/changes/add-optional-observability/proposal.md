# Proposal

## Why

The dashboard writes warnings only to console output. Without metrics or traces, it is hard to see why a source went stale, how long polling takes, or how the application behaves after a restart. The single-node cluster is also expected to host more open-source applications, so a shared backend is more useful than tooling for one application. Telemetry must stay optional. The public image must keep working with no backend configured, and telemetry must not become a new way for household data to leak.

## What Changes

- Add optional OpenTelemetry logs, traces and metrics to the dashboard. OTLP export is enabled only when the standard `OTEL_EXPORTER_OTLP_*` runtime settings are supplied. Without them, behaviour stays as it is today: console logs only, with no exporter and no extra network traffic.
- Add custom low-cardinality signals for polling, keyed by energy area and outcome:
  - Poll duration.
  - Success and failure counts.
  - Age of cached data.
  - Spans for Home Assistant REST and websocket reads.
- Redact telemetry before export:
  - Allow sanitized dashboard and Home Assistant URLs only in internal log bodies, including Home Assistant hosts and entity IDs in reviewed paths. Never export credentials, URL user-info, queries, fragments, provider payloads, or readings.
  - Filter out health checks, static assets and Blazor transport noise.
- Add a development-only Aspire AppHost that runs the dashboard in synthetic mode with the Aspire dashboard, so the local flow can be inspected without household access. The AppHost is not part of the image build context and is not published.
- Document an optional, vendor-neutral, open-source cluster observability stack that other applications can share:
  - OpenTelemetry Collector as the single ingestion point.
  - Grafana Loki for logs.
  - Grafana Tempo for traces.
  - Prometheus for metrics, ingested through OTLP.
  - Grafana for querying.

  The stack comes with pinned versions, explicit time-based retention, disk budgets, and placeholder-only public manifests.
- Add persistent-storage and capacity prerequisites to the cluster rollout, and stage it as:
  1. Collector, Loki and Grafana.
  2. Then Tempo and Prometheus.

  Telemetry history is disposable and is excluded from the backup scope.

## Capabilities

### New Capabilities

- `application-telemetry`: optional, privacy-preserving OpenTelemetry logs, traces and metrics emitted by the dashboard, including the opt-in rules, redaction, cardinality limits and failure isolation.
- `local-orchestration`: a development-only Aspire AppHost that runs the dashboard with synthetic data and a local telemetry viewer, kept outside published artifacts.
- `observability-platform`: a shared, optional in-cluster telemetry backend, covering ingestion, storage, retention, capacity and access boundaries, plus private deployment inputs.

### Modified Capabilities

None. Existing requirements are unchanged:

- Runtime configuration, health, safe logging, the build-input allowlist and the privacy gate stay as they are.
- New requirements reference these existing guarantees rather than redefining them.

## Impact

- **Code:**
  - `src/HomeEnergyDashboard.Web/Program.cs`: telemetry registration.
  - `src/HomeEnergyDashboard.Infrastructure/Data/*`: polling and Home Assistant instrumentation.
  - New `src/HomeEnergyDashboard.AppHost` project, added to `HomeEnergyDashboard.slnx` but not to the image.
- **Dependencies:** OpenTelemetry .NET packages for hosting, OTLP export, and ASP.NET Core and runtime instrumentation; the in-memory exporter and WebApplicationFactory for tests only; Aspire AppHost SDK and CLI for local development only.
- **Build and release:**
  - Image size grows slightly because of the OpenTelemetry assemblies.
  - The `.dockerignore` allowlist and its reviewed hash change only if new application source files are added.
  - The privacy gate and SBOM review must cover the new packages.
- **Cluster:**
  - New optional `observability` namespace, Helm charts and persistent volumes.
  - Requires a StorageClass and measured memory and disk headroom before installation.
  - The dashboard deployment gets optional private OTLP endpoint settings.
- **Documentation:** README telemetry and local-development sections, `infra/observability` placeholder examples, and new ROADMAP entries.
