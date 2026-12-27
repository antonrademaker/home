# Optional observability

OpenTelemetry Collector, Loki, Tempo, Prometheus and Grafana for the single-node
Talos cluster. Design and verification steps are in the
[`add-optional-observability`](../../openspec/changes/archive/2026-12-27-add-optional-observability/) change.
Telemetry history is disposable: losing a volume loses history, not configuration.

Files here are examples with placeholders. Keep the real host names, issuer
group, disk selector and credentials in ignored private storage, and never commit
rendered Secrets. Versions are pinned in `versions.yaml`.

| File | Purpose |
| --- | --- |
| `talos-observability-volume.example.yaml` | Talos `UserVolumeConfig` on a dedicated disk, mounted at `/var/mnt/observability-data` |
| `observability-storage.example.yaml` | Dedicated local-path provisioner and the `observability-local` StorageClass (reclaim `Delete`, `WaitForFirstConsumer`) |
| `observability-storage-check.example.yaml` | Disposable claim and pod that write and read the volume as a non-root user |
| `observability-base.example.yaml` | Namespace (Pod Security `restricted`), HTTPS redirect, DNS-01 issuer and Grafana certificate |
| `otel-collector-values.example.yaml` | Collector: memory limiter, Kubernetes attributes, attribute deletion, token masking, bounded exporter queues |
| `loki-values.example.yaml` | Loki single binary, 168h retention through the compactor |
| `tempo-values.example.yaml` | Tempo monolithic, 72h block retention |
| `prometheus-values.example.yaml` | Prometheus server with the OTLP receiver, 14d / 4GB retention, no scrape targets beyond itself |
| `grafana-values.example.yaml` | Grafana with anonymous access off, admin from a Secret, provisioned data sources and dashboard |
| `dashboard-home-energy.json` | Poll outcomes, poll duration, data age, HTTP rate and latency, warnings and errors |

## Install order

1. Attach a dedicated disk, apply the Talos volume, then the storage manifests.
   Run the storage check, delete it, and confirm the claim's directory is removed.
2. Create the namespace and issuer from `observability-base`, plus two private
   Secrets: `ovh-dns-credentials` for DNS-01 and `grafana-admin` with
   `admin-user` and `admin-password`.
3. Install Loki, Tempo and Prometheus, then the Collector, then Grafana:

   ```text
   helm upgrade --install loki grafana-community/loki --version 22.8.0 -n observability -f loki-values.yaml
   helm upgrade --install tempo grafana-community/tempo --version 3.2.2 -n observability -f tempo-values.yaml
   helm upgrade --install prometheus prometheus-community/prometheus --version 31.3.1 -n observability -f prometheus-values.yaml
   helm upgrade --install otel-collector open-telemetry/opentelemetry-collector --version 0.185.0 -n observability -f otel-collector-values.yaml
   kubectl -n observability create configmap grafana-dashboards-home-energy --from-file=home-energy.json=dashboard-home-energy.json
   helm upgrade --install grafana grafana-community/grafana --version 15.7.0 -n observability -f grafana-values.yaml
   ```

4. Point an application at the Collector with
   `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector.observability.svc.cluster.local:4318`.

## Design notes

- All backends and the Collector use ClusterIP Services. Only Grafana has an
  Ingress, with HTTPS, a publicly trusted certificate through DNS-01, and login
  required. Resolve its host name on the LAN only.
- The Collector's `batch` processor is deprecated. Batching is configured on each
  exporter with `sending_queue.batch`, with a bounded queue and retry that gives up
  after five minutes.
- `alternateConfig` replaces the chart's default receivers instead of merging them.
- Every signal passes attribute deletion for full URLs, query strings, client
  addresses, user agents, HTTP headers, Blazor circuit IDs and secret-like keys.
  Logs and traces also pass a transform that keeps at most four characters of a
  Guider player token, leaving route templates such as `{Token}` intact, and span
  names of the form `Circuit <id>` are shortened to `Circuit`.
- Data sources and the dashboard come from configuration, not from Grafana's
  volume, so they return after a restart or a lost volume.
