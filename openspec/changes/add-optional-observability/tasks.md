# Tasks

Roadmap IDs: OBS-01 covers groups 1–3, OBS-02 group 4, OBS-03 group 5, OBS-04 group 6 and OBS-05 group 7. Groups 1–4 need no cluster access. Groups 5–7 change the private cluster and require explicit operator approval before each install.

## 1. Telemetry foundation (OBS-01)

- [x] 1.1 Add the OpenTelemetry packages to the Web project: Extensions.Hosting, Exporter.OpenTelemetryProtocol, Instrumentation.AspNetCore and Instrumentation.Runtime. Add Exporter.InMemory to the test project. Use the NuGet tools to choose current stable versions with no known vulnerabilities. Verify that `dotnet build` succeeds in Release.
- [x] 1.2 Add `AddDashboardTelemetry()` and call it from `Program.cs`. It registers logging, tracing and metrics with `UseOtlpExporter()` only when `OTEL_EXPORTER_OTLP_ENDPOINT` is configured. A malformed endpoint logs a fixed diagnostic and leaves the dashboard serving.
  Add a compatible test-only `Microsoft.AspNetCore.Mvc.Testing` dependency and use `WebApplicationFactory` to verify that:
  - with no endpoint, no `TracerProvider` or `MeterProvider` is registered;
  - with a valid endpoint, the providers are registered;
  - with a malformed endpoint, the endpoint value does not appear in the logs.
- [x] 1.3 Configure the ASP.NET Core trace filter. Exclude `/health/*`, static assets, `/_blazor*` and `/_framework*`, and record no client address, user agent or query string. Enable only the `Microsoft.AspNetCore.Hosting`, runtime and `HomeEnergyDashboard` meters. Verify with in-memory exporter tests that:
  - `/health/live` produces no span;
  - `/api/dashboard` produces one span with the route template.
- [x] 1.4 Add span and log-record processors that enforce the attribute allowlist and export only reviewed log bodies. Disable automatic formatted messages and scopes. Add sanitized dashboard URL diagnostics for reviewed routes; verify the exported body contains the approved URL and no raw framework message, unlisted attribute, exception, query, fragment or user-info.
- [x] 1.5 Update `.dockerignore` for every new source file and update `dockerignore_sha256` in `scripts/privacy/reviewed_build_inputs.json`. Verify by running `tests/test_review_build_inputs.py` and the Release test suite.

## 2. Polling and Home Assistant instrumentation (OBS-01)

- [x] 2.1 Add the `HomeEnergyDashboard` `ActivitySource` and `Meter` in Infrastructure, with fixed enums for operations, outcomes and error categories. Verify that the code compiles and that a test enumerates the allowed label keys and values.
- [x] 2.2 Instrument `EnergyPollingService`:
  - a `poll <area>` span;
  - the `home_energy.poll.duration` histogram;
  - the `home_energy.poll.count` counter;
  - the `home_energy.data.age` observable gauge, computed from `DashboardCache`.

  Cover success, failure, timeout and invalid configuration. Verify with `MeterListener` and `ActivityListener` tests using the synthetic data source and a fake `TimeProvider`.
- [x] 2.3 Add `home-assistant <operation>` spans in `HomeAssistantEntityClient` and the websocket client, with only `peer.service`, `energy.area`, `outcome` and `error.type`. Do not register HttpClient instrumentation or the `System.Net.Http` source. Verify with a test that no `url.*` or `server.*` attribute is exported.
- [x] 2.4 Add sanitized Home Assistant URL diagnostics for reviewed operations and a sentinel privacy test. Exercise success, error and timeout through a fake handler and websocket. Verify that the synthetic host and entity IDs are retained only in the sanitized log bodies, and credentials, URL user-info, queries, fragments, payloads and readings do not appear in any exported signal.

## 3. Application documentation and release readiness (OBS-01)

- [x] 3.1 Add a README section on optional telemetry. Cover the `OTEL_*` variables, the default (off), what is and is not exported, and an example private ConfigMap entry with a placeholder endpoint. Verify that the README states the opt-in rule and the exclusions in the `application-telemetry` spec.
- [x] 3.2 Add the telemetry variables as commented placeholders in `infra/dashboard/application.example.yaml`. Verify that the example contains no real values.
- [x] 3.3 Build the OCI candidate and run the privacy gate, locally or with the non-publishing candidate workflow. Verify that:
  - the gate passes;
  - the new packages appear correctly in the SBOM review;
  - a container started without `OTEL_*` variables passes the existing lifecycle checks unchanged.

## 4. Local Aspire environment (OBS-02)

- [x] 4.1 Confirm that the current Aspire CLI and AppHost SDK support the repository's .NET 11 SDK. Verify with `aspire --version` and a throwaway `aspire new` build. If they are not supported, use the standalone Aspire dashboard fallback from design decision 6 for tasks 4.2–4.5.
- [x] 4.2 Create `src/HomeEnergyDashboard.AppHost`, either with `aspire init` or as a C# project AppHost, and add it to `HomeEnergyDashboard.slnx`. Verify that the AppHost project builds in Release.
- [x] 4.3 Wire the Web project as a resource with synthetic mode and external HTTP endpoints. Add optional secret parameters for real-data mode, sourced from user secrets only. Verify that `aspire start --non-interactive` and `aspire wait dashboard` work, and that `aspire otel logs`, `aspire otel traces` and the metrics view show poll signals.
- [x] 4.4 Verify that the AppHost is excluded from the image. Check that `.dockerignore` has no AppHost entry, that the Dockerfile has no AppHost `COPY`, and that the privacy-gate build context review passes.
- [x] 4.5 Add an AppHost build step to CI that runs no containers. Document the local workflow in the README: prerequisites, `aspire start`, opting into real data through user secrets, and that local telemetry is disposable. Verify that CI passes on the PR.

## 5. Cluster storage and capacity (OBS-03)

- [ ] 5.1 Measure current node headroom using `talosctl` statistics, node allocation and the live pod requests. Record the figures in `.private/PLAN.md` only. If the host allows, increase guest memory. Verify that the recorded headroom covers the design's initial requests plus a margin, or record a decision to reduce scope.
- [ ] 5.2 Add a sanitized Talos user-volume patch example and pinned local-path-provisioner configuration under `infra/talos/` or `infra/observability/`, and update `versions.yaml`. Apply the private patch. Verify by binding a test PVC, writing to it, deleting it, and confirming that the volume is separate from the system disk.

## 6. Phase A: Collector, Loki and Grafana (OBS-04)

- [ ] 6.1 Add `infra/observability/` with `versions.yaml`, pinned chart and image versions, placeholder `*.example.yaml` values and a README. Verify that the chart sources are the currently maintained repositories and that the examples pass `helm template` with no real values.
- [ ] 6.2 Install the Collector with `memory_limiter`, `k8sattributes`, attribute deletion, `batch`, bounded `sending_queue` and retry with a maximum elapsed time. Use only ClusterIP Services. Verify that the pod is ready and that OTLP is reachable only inside the cluster.
- [ ] 6.3 Install Loki as a single binary on a PVC, with compactor retention of 168h and low-cardinality labels. Verify that the retention configuration is active in the running configuration and that a test log is queryable.
- [ ] 6.4 Install Grafana with anonymous access disabled, admin credentials from a private Secret, and data sources provisioned from configuration. Verify access through `kubectl port-forward`, and that unauthenticated access is refused.
- [ ] 6.5 Add the OTLP variables to the private dashboard ConfigMap, save a rollback snapshot and restart the deployment. Verify that dashboard logs appear in Grafana, `/health/sources` is unchanged, and a sample of exported logs contains no prohibited values; any household hosts or entity IDs appear only in approved sanitized URL bodies.

## 7. Phase B: Tempo, Prometheus and dashboards (OBS-05)

- [ ] 7.1 Install Tempo in monolithic mode on a PVC with 72h block retention, and enable the trace pipeline in the Collector. Verify that poll and request traces are visible in Grafana.
- [ ] 7.2 Install the Prometheus server with the OTLP receiver, 14d retention and a 4GB size limit on a 5Gi PVC, and enable the metrics pipeline in the Collector. Verify that the `home_energy.*` and HTTP metrics can be queried.
- [ ] 7.3 Provision a generic dashboard JSON for the energy dashboard: poll outcomes, poll duration, data age per area, and request rate and latency. Keep it in public `infra/observability/` with no household values. Verify that it loads from configuration after a Grafana pod restart.
- [ ] 7.4 Exercise failure and recovery:
  - Stop the Collector and verify that the dashboard keeps serving with healthy probes.
  - Delete a telemetry PVC and verify that the backend recovers with empty history and that Grafana is restored from configuration.

  Record the results in `.private/PLAN.md`.
- [ ] 7.5 Update the measured requests and limits, and complete the K8S-09 and OBS ROADMAP entries with public, generic evidence. Verify that the ROADMAP checkboxes are ticked only for verified items.

## Workflow follow-up

- Archive the change once OBS-01 to OBS-05 are verified, or split off unfinished cluster phases into a follow-up change before archiving.
