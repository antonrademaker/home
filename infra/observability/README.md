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
| `prometheus-values.example.yaml` | Prometheus server with the OTLP receiver, 14d / 4GB retention, and kubelet volume and resource metrics |
| `prometheus-rbac.example.yaml` | Read-only access to node metrics for Prometheus, without `nodes/proxy` |
| `grafana-values.example.yaml` | Grafana with anonymous access off, admin from a Secret, provisioned data sources and dashboard |
| `dashboard-home-energy.json` | Poll outcomes, poll duration, data age, HTTP rate and latency, warnings and errors |
| `dashboard-cluster.json` | Node and per-pod CPU and memory, volume usage |
| `grafana-alerting.example.yaml` | Alert rules, a webhook contact point and the notification policy |

## Install order

1. Attach a dedicated disk, apply the Talos volume, then the storage manifests.
   Run the storage check, delete it, and confirm the claim's directory is removed.
2. Create the namespace and issuer from `observability-base`, plus two private
   Secrets: `ovh-dns-credentials` for DNS-01, `grafana-admin` with
   `admin-user` and `admin-password`, and `grafana-alerting` with
   `GRAFANA_HA_WEBHOOK_URL`, the webhook that receives alert notifications.
3. Install Loki, Tempo and Prometheus, then the Collector, then Grafana:

   ```text
   helm upgrade --install loki grafana-community/loki --version 22.8.0 -n observability -f loki-values.yaml
   helm upgrade --install tempo grafana-community/tempo --version 3.2.2 -n observability -f tempo-values.yaml
   kubectl apply -f prometheus-rbac.yaml
   helm upgrade --install prometheus prometheus-community/prometheus --version 31.3.1 -n observability -f prometheus-values.yaml
   helm upgrade --install otel-collector open-telemetry/opentelemetry-collector --version 0.185.0 -n observability -f otel-collector-values.yaml
   kubectl -n observability create configmap grafana-dashboards-home-energy --from-file=home-energy.json=dashboard-home-energy.json
   kubectl -n observability create configmap grafana-dashboards-cluster --from-file=cluster.json=dashboard-cluster.json
   kubectl -n observability create configmap grafana-alerting-provisioning --from-file=alerting.yaml=grafana-alerting.yaml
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
- Prometheus scrapes the kubelet directly on port 10250 with a role that grants
  only `nodes/metrics`. The chart's default node jobs go through the API
  server's `nodes/proxy`, which also allows running commands in pods, so they
  stay disabled. Only volume usage and node and pod CPU and memory are kept.
- Alert rules live in a ConfigMap mounted into Grafana's provisioning folder
  rather than in Helm values, so Grafana's `{{ }}` templates are not rendered
  by Helm. The webhook URL is a secret and comes from an environment variable.
- Alerts:
  - data from an energy area older than 30 minutes;
  - no metrics from the dashboard or Guider for 10 minutes, which also covers
    a stopped Collector or Prometheus;
  - a volume over 80% full;
  - volume metrics missing.

  Alerts and their resolution are sent once per group, then repeated every
  12 hours while they last.
- Shared failure boundaries: alerts need Grafana, Prometheus and the receiving
  webhook. If Grafana, Prometheus or the node itself is down, no alert is
  sent; if the receiver is down, notifications are lost.
