# Dashboard deployment

Render `application.example.yaml` into ignored, access-restricted deployment storage.
Replace the example image with the **verified published digest** and the hostname
with the intended private ingress hostname. Keep household-specific renderings out
of Git and container build inputs. The example intentionally starts in synthetic
mode and needs no credentials. It does not configure production TLS.

The Deployment runs one non-root container with a read-only root filesystem,
resource budgets, and startup/readiness/liveness probes. Temporary files and ASP.NET
Data Protection keys use bounded ephemeral volumes. Pod replacement loses these
keys and existing interactive sessions reconnect; there are no persistent user
accounts. Revisit shared durable key storage before scaling to multiple replicas
or adding authentication. Source availability is diagnostic and does not trigger
restart loops when Home Assistant is temporarily unavailable.

The ClusterIP Service is reachable inside Kubernetes. Traefik exposes the Ingress
through the separately configured LAN-only LoadBalancer. Preserve its source-address
restrictions, do not add router forwards, and verify IPv6 behavior independently.

Use explicit private kubeconfig paths for every command:

```powershell
$kubeArgs = @('--kubeconfig', "$private/kubeconfig")
& $kubectl @kubeArgs apply -f "$private/application.yaml"
& $kubectl @kubeArgs rollout status deployment/dashboard -n home-energy
& $kubectl @kubeArgs get pods,service,ingress -n home-energy
```

Check `/health/live`, `/health/sources`, and the page through ingress. For an ingress
test before DNS is available, pass the configured hostname in the HTTP Host header.
Confirm the running container's `imageID` matches the approved digest. Test pod
replacement while synthetic data is active; the Deployment must recreate it.

## Private configuration and credentials

Create a **private** ConfigMap named `dashboard-runtime` with environment-style keys
such as `Energy__Mode`, `Energy__HomeAssistant__BaseUrl`, and
`Energy__EntityMappings__SolarProductionPower`. Use a private Secret named
`dashboard-credentials` for `Energy__HomeAssistant__Token`. Do not put credentials in
CLI literal arguments, logs, public YAML, or image build arguments. A Secret reference
is optional for synthetic mode; the application rejects real mode without required
configuration. Use a Home Assistant endpoint resolvable from the cluster; `.local`
multicast discovery on a laptop does not imply resolution inside Kubernetes.

Keep real-data mode disabled until trusted HTTPS and the intended access boundary
are verified. Supply credentials and settings from protected files:

```powershell
& $kubectl @kubeArgs apply -f "$private/runtime-secret.json"
& $kubectl @kubeArgs apply -f "$private/runtime-configmap.json"
& $kubectl @kubeArgs rollout restart deployment/dashboard -n home-energy
& $kubectl @kubeArgs rollout status deployment/dashboard -n home-energy
```

Environment variables are captured when a pod starts; changing the ConfigMap or
Secret alone does not refresh them. Never reapply the initial synthetic manifest
over an established real-data configuration unintentionally. After the first setup,
manage the Deployment/Service/Ingress separately from runtime settings.

## Certificate renewal monitoring

cert-manager renews a 90-day certificate about 30 days before expiry, so fewer than
~20 days remaining means renewal has failed. One option is Home Assistant's
Certificate Expiry integration for `<dashboard-host>:443`, plus a delayed template
problem sensor driving a notify automation. The delay suppresses brief check
failures, and on/off state changes yield one alert and one recovery message. This
monitors from inside the LAN and cannot report when Home Assistant itself is down.
To diagnose a failed renewal:

```powershell
& $kubectl @kubeArgs get certificate,certificaterequest,order,challenge -n home-energy
& $kubectl @kubeArgs describe certificate <certificate-name> -n home-energy
& $kubectl @kubeArgs logs -n cert-manager deploy/cert-manager --tail 100
& $kubectl @kubeArgs logs -n cert-manager -l app.kubernetes.io/name=cert-manager-webhook-ovh --tail 100
```

Common causes are an expired or revoked DNS provider credential, the webhook pod
failing to start, or DNS-01 self-checks against stale recursive resolvers.

## Releases and rollback

Record the prior image digest and the private configuration revision before updates.
Deploy only images that passed the publication privacy gate. Use `kubectl set image`
with the new digest, wait for rollout, then check health and ingress. Use
`kubectl rollout history deployment/dashboard -n home-energy` to inspect revisions
and `kubectl rollout undo deployment/dashboard -n home-energy --to-revision <N>`
for an explicitly selected prior revision. Rollout undo restores the pod template;
it does **not** restore separately changed ConfigMaps or Secrets. Restore their
matching private revision and restart the Deployment when needed.

Check compatibility before rolling back to an earlier image:

- The dashboard keeps no persistent state, so an earlier image reads the same data
  sources without migration.
- The earlier image must start with the current runtime configuration. Compare the
  configuration keys between the two releases; restore the matching private
  configuration revision if a key was renamed or became required.
- Releases without optional telemetry ignore the `OTEL_*` settings. While such a
  release runs, "not reporting" alerts fire once their absence window passes.
- `rollout undo` does not update the `kubectl.kubernetes.io/last-applied-configuration`
  annotation. If the Deployment is managed with `kubectl apply`, re-apply the
  intended manifest afterwards.

HTTPS requires a separate cert-manager Issuer and Certificate, followed by a TLS
Ingress reference. Verify staging DNS-01 issuance before production and enable HTTP
redirect only once the trusted certificate is Ready. Automatic renewal requires a
DNS API or a deliberately configured certificate-validation delegation; manual TXT
records alone do not provide unattended renewal.

cert-manager checks DNS-01 propagation with the cluster resolver by default. A home
router can cache stale delegation after a nameserver change and stall that check.
If so, set the chart values `dns01RecursiveNameservers` (public resolvers) and
`dns01RecursiveNameserversOnly: true`.
