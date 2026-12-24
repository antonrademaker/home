# Design

## Context

See `proposal.md` for motivation and the three `specs/` files for required behaviour.

Current state relevant to the approach:

- **Logging.** `Program.cs` registers no telemetry. `EnergyPollingService` and the Home Assistant clients log fixed-template warnings, such as `Energy area {Area} request failed.`, without exception objects or payloads.
- **Home Assistant access.**
  - REST reads use the typed `HttpClient` in `HomeAssistantEntityClient`. Their URL paths contain entity identifiers, and the host is household configuration.
  - Websocket reads use `ClientWebSocketConnector`, for weather forecast subscriptions and recorder statistics.
- **Image build.**
  - The Dockerfile copies only the four application projects.
  - `.dockerignore` denies unlisted `src/` children. A new `src/` project is therefore excluded automatically.
  - New files inside an allowed project must be added to the allowlist, and the reviewed `.dockerignore` hash must be updated.
- **Toolchain.** The solution targets the .NET 11 SDK (`global.json`). CI runs only the test project.
- **Cluster deployment.** Cluster-specific capabilities, access details, measured capacity and deployment decisions are maintained in private deployment planning. Public artifacts describe only generic prerequisites and placeholder configuration.

## Goals / Non-Goals

**Goals:**

- Keep a single generic image whose telemetry is controlled entirely by standard `OTEL_*` runtime variables.
- Protect telemetry privacy at two layers:
  - In the application: no sensitive attributes are created and an allowlist is applied at export.
  - In the Collector: unexpected attributes are deleted.
- Provide a local loop (`aspire start`) that shows the same signals the cluster will receive.
- Gate installation on measured capacity and persistent storage; keep components optional and replaceable behind the Collector.

**Non-Goals:**

- Alerting and notification routing. OPS-09 remains a separate task. Grafana alerting can build on this later.
- Collecting stdout logs from applications without OTLP support, for example through a DaemonSet `filelog` receiver. This can be added later for other applications.
- Browser or real-user telemetry from the Blazor client.
- Backing up telemetry data, high availability, and multi-node object storage.
- Adopting Aspire `ServiceDefaults` resilience or service-discovery defaults.
- Deploying the cluster with Aspire.

## Decisions

### 1. Gate the OpenTelemetry SDK on `OTEL_EXPORTER_OTLP_ENDPOINT`

The Web project registers the OpenTelemetry SDK, with `UseOtlpExporter()`, only when the endpoint is configured. The endpoint comes through `IConfiguration`, so it can be set by environment variable or the private ConfigMap. Protocol, headers and service name use the standard `OTEL_*` variables. Arbitrary resource attributes are not forwarded.

When the endpoint is absent, no provider or exporter is registered. Console logging stays unchanged, which satisfies the "no network" scenario cheaply.

- *Alternative: always register providers and skip only the exporter.* This adds overhead and a source of failure for no benefit.
- *Alternative: an application-specific setting such as `Telemetry:Enabled`.* This duplicates the standard variables and does not match what Aspire injects.

### 2. Use no `ServiceDefaults` project

The Aspire template's `ServiceDefaults` would add another project to the image, the allowlist and the SBOM. It would also bring in standard resilience handlers, which change Home Assistant retry and timeout behaviour that APP-06 and APP-07 deliberately control.

Instead, a small `AddDashboardTelemetry()` extension in the Web project mirrors the OpenTelemetry portion of the template.

- *Alternative: a stripped-down `ServiceDefaults` project.* This adds an extra build input with little reuse while there is only one service.

### 3. Use manual upstream spans instead of HttpClient instrumentation

The SDK registers neither `OpenTelemetry.Instrumentation.Http` nor the `System.Net.Http` activity source. Their default attributes include `url.full`, `server.address` and paths that contain entity identifiers.

Instead, the Infrastructure layer owns an `ActivitySource` and a `Meter`, named `HomeEnergyDashboard`. It emits these spans:

- `poll <area>`;
- `home-assistant <operation>`, where the operation is a fixed enum: `states`, `forecast-action`, `forecast-subscribe` or `statistics`.

The only attributes are `energy.area`, `outcome`, `peer.service=home-assistant` and `error.type`, which uses a fixed category.

Exception messages are never recorded: no exception is passed to `RecordException`, and status descriptions use fixed codes. Websocket reads get the same treatment.

- *Alternative: HttpClient instrumentation with `EnrichWithHttpRequestMessage` redaction.* This is fragile: new semantic-convention attributes could leak with a package upgrade.

### 4. Apply an export-side attribute allowlist in the application

A custom `BaseProcessor<Activity>` and a log-record processor remove any attribute key that is not on the reviewed allowlist. Unknown keys are dropped silently.

- Export only reviewed application log templates and bounded arguments. Keep framework and typed `HttpClient` request logs out of OTLP without changing console logging.
- Build URL diagnostics from reviewed dashboard routes and Home Assistant operations. Render the scheme, host, optional port and approved path into the log body; preserve Home Assistant hosts and entity IDs in those paths. Never forward arbitrary framework message text or export the URL as a structured attribute. Omit user-info, queries and fragments, and suppress URL diagnostics for unrecognized paths.
- Disable `IncludeScopes` and `IncludeFormattedMessage` for automatic capture. Strip exceptions and construct the exported body from the reviewed template and its validated values.

This protects against future instrumentation or log changes. A test enumerates the allowlist and feeds sentinel values through every path.

- *Alternative: rely only on Collector redaction.* This fails when telemetry is sent directly to the Aspire dashboard or to another backend.

### 5. Select instrumentation narrowly

| Signal | Sources |
| --- | --- |
| Traces | ASP.NET Core instrumentation, with a filter that excludes `/health/*`, static assets, `/_blazor*` and `/_framework*`, plus `HomeEnergyDashboard`. Client address, user agent and query string are not recorded. |
| Metrics | `Microsoft.AspNetCore.Hosting` (`http.server.request.duration` by route), runtime instrumentation, and `HomeEnergyDashboard`. Kestrel connection meters are not enabled. |
| Logs | The OpenTelemetry logging provider exports reviewed messages as described above, alongside unchanged console logging. |

Custom instruments:

- `home_energy.poll.duration`: a histogram in seconds, labelled with `energy.area` and `outcome`.
- `home_energy.poll.count`: a counter with the same labels.
- `home_energy.data.age`: an observable gauge in seconds, labelled with `energy.area` and computed from `DashboardCache` timestamps.

Sampling defaults to always-on; the poll volume is about 15k spans per day. It can be overridden through `OTEL_TRACES_SAMPLER`.

### 6. Add a C# project AppHost: `src/HomeEnergyDashboard.AppHost`

The AppHost is a standard C# project in `HomeEnergyDashboard.slnx` using `Aspire.Hosting.AppHost` and `Aspire.Hosting.Dotnet`, with the matching Aspire CLI supplying local orchestration.

It declares a single project resource for the Web project:

- synthetic mode set through the existing configuration key;
- external HTTP endpoints;
- optional real-data parameters, declared with `AddParameter(..., secret: true)` and sourced from user secrets.

Aspire injects the `OTEL_*` variables, so decision 1 lights up automatically. The project is never copied into the image because of the Dockerfile and `.dockerignore` rules described in Context.

CI builds the AppHost without running it, so it needs no container runtime.

- *Alternative: a file-based `apphost.cs`.* It is less familiar in IDE tooling and in the solution file; both work.
- *Alternative: a standalone Aspire dashboard container that receives telemetry from `dotnet run`.* This is kept as the documented fallback if the Aspire SDK and the .NET 11 toolchain prove incompatible.

### 7. Route all cluster telemetry through one OpenTelemetry Collector Deployment

The Collector is the upstream OpenTelemetry Collector, using the Kubernetes distribution, deployed in a dedicated namespace.

```text
apps --OTLP(4317/4318)--> otel-collector
   receivers:  otlp
   processors: memory_limiter → k8sattributes (namespace, pod, deployment only)
               → attributes/resource delete (url.*, client.address, user_agent.*,
                 http.request.header.*, authorization-like keys) → batch
   exporters:  otlphttp → Loki /otlp            (logs)
               otlp     → Tempo                 (traces)
               otlphttp → Prometheus /api/v1/otlp (metrics, OTLP receiver enabled)
   each exporter: sending_queue bounded, retry_on_failure with max_elapsed_time
```

Every backend now ingests OTLP natively, so no vendor-specific exporters or contrib build are needed.

- *Alternative: Grafana Alloy.* It is capable, but it is a vendor distribution. The upstream Collector keeps the "open and replaceable" goal.
- *Alternative: applications push directly to each backend.* That couples every application to the backend choice.

### 8. Use Grafana OSS with single-process Loki, Tempo and Prometheus on persistent storage

| Component | Mode | Retention |
| --- | --- | --- |
| Collector | Deployment with bounded queues | — |
| Loki | SingleBinary, filesystem, compactor `retention_enabled` | `retention_period: 168h` |
| Grafana | Provisioned data sources and dashboards from configuration | — |
| Tempo | Monolithic, local backend, compactor `block_retention` | `72h` |
| Prometheus | OTLP receiver enabled, explicit time and size limits | `14d` and configured size limit |

Each stateful backend uses explicitly sized persistent storage. Resource requests, limits and volume sizes are set only after deployment-specific capacity measurements; these measurements stay in private planning.

Loki uses low-cardinality labels: `service_name`, `k8s_namespace_name`, `k8s_deployment_name` and `severity`. Everything else stays as structured metadata.

- *Alternative: SigNoz.* It has a good single UI, but ClickHouse and ZooKeeper need far more memory than this node has.
- *Alternative: kube-prometheus-stack.* It is too heavy for phase 1. Cluster and node metrics can be added later as a separate, scoped task.
- *Alternative: Elasticsearch or OpenSearch.* These are heavier and use a different licence model.

### 9. Provide isolated persistent storage

Use a dedicated persistent volume and provisioner appropriate to the target cluster. Keep telemetry data separate from system and application data so capacity pressure or telemetry loss cannot impair application recovery. Select and size the storage implementation only after reviewing cluster-specific capacity and failure characteristics.

### 10. Keep access private and choose packaging

| Concern | Approach |
| --- | --- |
| Service exposure | Every Service is ClusterIP. |
| Grafana access | Keep the query interface private and authenticated, using the approved ingress boundary or a private operator access method. |
| Grafana sign-in | Anonymous access is disabled, and the admin credentials come from a private Secret. |
| Public repository content | `infra/observability/` with `versions.yaml` (pinned charts and images), `*.example.yaml` values containing placeholders, and a README. |
| Private content | Real values files, hostnames, Secrets, dashboards and capacity measurements stay in private deployment storage. |

## Risks / Trade-offs

- **[Resource pressure]**
  - Stage the rollout: Collector, Loki and Grafana first.
  - Set explicit requests and limits, plus the `memory_limiter`.
  - Gate installation on measured headroom.
  - Add capacity or reduce the installed scope if headroom is insufficient.
- **[A full disk stops ingestion]**
  - Use isolated persistent storage.
  - Set Prometheus `retention.size` below the PVC size, because compaction can temporarily exceed the size limit.
  - Watch Loki and Tempo volume use in Grafana.
- **[Future instrumentation leaks household data]**
  - Rely on the application allowlist processor, Collector attribute deletion and sentinel tests.
  - Add a reviewer checklist item for new instrumentation packages.
- **[Aspire SDK lags .NET 11]**
  - Verify compatibility first.
  - Otherwise use the standalone Aspire dashboard container fallback described in decision 6.
- **[Network isolation varies by cluster]**
  - Collector and backends are reachable from any pod in the cluster.
  - Use ClusterIP-only Services and add no write credentials.
  - Review network-policy enforcement before installation and document any compensating controls.
- **[Image grows]**
  - The OpenTelemetry assemblies add a few MB.
  - The privacy gate and SBOM review must cover them before release.
- **[Chart repository changes]**
  - Some Grafana charts have moved between community and official repositories.
  - Verify the maintained source when pinning versions.

## Migration Plan

1. **Application, behind the opt-in.** Release a new minor version. With no `OTEL_*` variables set, production behaviour is unchanged, so deploy by digest as usual.
2. **Local development.** The AppHost lands in the same or a follow-up PR. It has no production impact.
3. **Cluster preparation.**
   - Measure available capacity and verify that existing workloads and control-plane services retain a safety margin.
   - Provide isolated persistent storage and verify it with a disposable test volume.
4. **Phase A.** Install the Collector, Loki and Grafana. Add the OTLP variables to the private dashboard ConfigMap and restart the deployment. Verify logs in Grafana and run a sentinel check.
5. **Phase B.** Add Tempo and Prometheus, enable the trace and metric pipelines in the Collector, and provision the dashboard JSON.

**Rollback**

- Remove the `OTEL_*` variables from the private dashboard configuration and restart. Export stops, and the application is unaffected.
- Uninstall the observability releases and remove their namespace.
- Telemetry PVC data is disposable.

## Open Questions

- Storage sizes, resource requests and limits, to be decided from private capacity measurements.
- Private query access and certificate configuration, to be decided with the deployment operator.
- Whether to add node and cluster metrics, through kubelet/cAdvisor scraping or metrics-server, in a later change.
