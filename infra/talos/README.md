# Single-node Talos hosting

Keep actual inputs, downloaded tools, generated secrets, and operational evidence
in ignored private storage with restricted permissions. These files are never
application build inputs. Select supported versions and verify downloads before use.

## Virtual hardware

Use a thin-provisioned system disk with Talos-managed partitions, fixed memory
(minimum and maximum equal; ballooning and memory hotplug disabled), host CPU,
Q35/UEFI without pre-enrolled Secure Boot keys, and VirtIO SCSI/networking.
There is no application data disk while the dashboard remains stateless.
Container images, logs, and etcd still consume system-disk space.

`proxmox-guest.sh` accepts explicit inputs and runs on the authorized Proxmox host:

```text
bash proxmox-guest.sh inspect|create|verify ID NAME STORAGE ISO MEMORY_MIB CORES DISK_GIB BRIDGE OWNER ISO_SHA256
```

Before create, verify capacity, existing guest backups, an unused ID, and address
allocation. Record a unique ownership token privately. Inspect validates inputs and
the ISO checksum. Create refuses occupied IDs and orphan disks and leaves the VM
stopped. Verify requires matching recorded ownership. No operation deletes disks,
resets a cluster, or silently changes an existing guest. After a partial failure,
inspect the guest and disk ownership manually before retrying.

Boot the verified ISO, discover the temporary DHCP address, and identify the target
by its recorded MAC address before applying configuration. Install a pinned Image
Factory installer containing the QEMU guest-agent extension, then enable the guest
agent in Proxmox after installation. Keep the installer digest and schematic with
recovery metadata. Generate machine configuration only into protected private files;
never print secrets or merge credentials into unrelated default contexts.

## Networking

Allocate distinct node and ingress addresses outside conflicting DHCP allocation.
The node hosts authenticated Talos and Kubernetes APIs. MetalLB layer-2 advertises
the ingress address for Traefik's LoadBalancer Service. Pods retain cluster-internal
addresses. DNS points at ingress, not the node's administrative endpoint.
Do not add router port forwards. Scope MetalLB speaker privileges to its namespace.

Node ingress filtering does not protect all forwarded Service traffic. Verify
workload restrictions separately, including IPv6 behavior. Test a synthetic route
before connecting household data or configuring production DNS/TLS.

## Recovery

Bootstrap etcd once only. Export and verify an etcd snapshot outside the VM and
retain machine secrets, configuration, client credentials, versions, and image
schematic. A snapshot or VM archive integrity check is not a full restore test.
Encryption, offsite retention, unattended maintenance, and a complete restore
exercise are separately tracked work.

## Bootstrap and administration commands

Examples below use PowerShell variables for private inputs. Set `$talos`, `$kubectl`,
and `$helm` to verified tool paths; `$private` to a protected ignored directory;
`$node`, `$maintenanceAddress`, `$clusterName`, and `$installerDigest` from your
private deployment record. The example node patch uses documentation-only addresses
and must be rendered privately. Never use `--force` to regenerate established secrets.

```powershell
& $talos gen secrets -o "$private/secrets.yaml"
& $talos gen config $clusterName "https://${node}:6443" `
  --with-secrets "$private/secrets.yaml" --output-dir $private `
  --output-types controlplane,talosconfig --kubernetes-version 1.37.1 `
  --install-disk /dev/sda --install-image $installerDigest `
  --config-patch-control-plane "@$private/node-patch.yaml"
& $talos validate --config "$private/controlplane.yaml" --mode metal --strict
& $talos apply-config --insecure --nodes $maintenanceAddress `
  --file "$private/controlplane.yaml"
$talosArgs = @('--talosconfig', "$private/talosconfig", '--nodes', $node, '--endpoints', $node)
# ONCE, only for a newly installed, unbootstrapped cluster:
& $talos @talosArgs bootstrap
& $talos @talosArgs kubeconfig "$private/kubeconfig"
$kubeArgs = @('--kubeconfig', "$private/kubeconfig")
& $kubectl @kubeArgs get nodes -o wide
& $kubectl @kubeArgs get pods -A
& $talos @talosArgs etcd status
& $talos @talosArgs health --wait-timeout 50s
```

Talos 1.14 generates multi-document configuration. The patch removes the default
control-plane scheduling taint and external-load-balancer exclusion label from
`KubeNodeConfig`, sets `HostnameConfig` and `ResolverConfig`, and permits pod access
to the Kubernetes API explicitly. Apply this patch to the **control plane**, not
worker configuration. Firewall defaults block unsolicited host traffic, including
IPv6; permitted API client ranges are private deployment inputs. No SSH daemon is
installed. Preserve default pod/service networking unless changes are intentional.

After initial configuration, use authenticated `apply-config`. For firewall
experiments, use `--mode try` and verify access before making changes permanent.
Use `get nftableschains -o yaml`, `netstat --listening --tcp`, `services`, and
`logs kubelet --tail 20` for diagnostics. Keep diagnostic output private.

## Install and verify controllers

Use explicit kubeconfig arguments for Helm as well. Keep Helm cache/config/data
directories private. Pin versions from `versions.yaml`, review chart changes, and
render synthetic examples with `helm template` before live use.

1. Create `metallb-system`; label only that namespace's Pod Security enforcement
   `privileged` for the layer-2 speaker's host-network requirements. Install MetalLB
   with `metallb-values.yaml`, wait for controller and speaker readiness, then apply
   a private rendering of `metallb-pool.example.yaml`.
2. Install Traefik in `ingress-system` with a private rendering of
   `traefik-values.example.yaml`. The single-address pool uses explicit allocation;
   the Service selects it via annotations. `externalTrafficPolicy: Local` preserves
   client addresses, and `loadBalancerSourceRanges` limits accepted sources.
   Ordinary NodePorts are disabled. The health-check NodePort and host metrics must
   remain protected by node policy. The admin dashboard is disabled; the container
   runs non-root, drops capabilities, and has a read-only root filesystem.
3. Install cert-manager in `cert-manager` with `crds.enabled=true`. Verify its
   controller, cainjector, webhook, and startup API check. Install no production
   issuer until the separate DNS-01 setup. No trusted production TLS exists yet.

Example Helm command shape:

```powershell
& $helm upgrade --install traefik traefik --repo https://traefik.github.io/charts `
  --version 43.0.0 --namespace ingress-system --create-namespace `
  --kubeconfig "$private/kubeconfig" -f "$private/traefik-values.yaml" --wait
& $kubectl @kubeArgs apply -f infra/talos/smoke-test.yaml
& $kubectl @kubeArgs get pods -n hosting-smoke
& $kubectl @kubeArgs exec -n hosting-smoke probe -- nslookup web.hosting-smoke.svc.cluster.local
& $kubectl @kubeArgs exec -n hosting-smoke probe -- wget -qO- -T 5 http://web/
curl.exe --fail -H 'Host: smoke.example.test' "http://$ingressAddress/"
```

Expected web response: `hosting-smoke-ok`. Test from a permitted LAN client and an
excluded source. Check unauthenticated Kubernetes API calls return 401 and Talos
rejects missing client certificates. Test IPv6 separately; record inaccessible WAN
test paths rather than claiming externally verified isolation. A passing LAN test
alone does not prove a firewall boundary. Keep DNS and household data out of tests.

For rollback, inspect `helm history RELEASE --namespace NAMESPACE`, then use
`helm rollback RELEASE REVISION --namespace NAMESPACE --wait` with the explicit
kubeconfig. A first installation has no prior revision: inspect failures rather
than deleting CRDs or namespace contents automatically. Reverting chart releases
does not necessarily revert CRDs; check the selected chart's upgrade guidance.

## Snapshot and restart exercise

```powershell
& $talos @talosArgs etcd snapshot "$private/etcd.snapshot"
& $talos @talosArgs reboot --wait=false
# Once the API returns:
& $talos @talosArgs health --wait-timeout 50s
& $kubectl @kubeArgs get pods -A
curl.exe --fail -H 'Host: smoke.example.test' "http://$ingressAddress/"
# Only after verification, remove this disposable test namespace:
& $kubectl @kubeArgs delete namespace hosting-smoke
```

`talosctl etcd snapshot` reports snapshot database metadata. Independently validate
its trailing SHA256 checksum or use matching `etcdutl` snapshot tooling. Retain the
snapshot with original machine secrets/configuration, credentials, controller values,
image schematic/digest, and versions outside the VM. Local file permissions do not
replace encrypted offsite copies.

If the guest-agent device was enabled after boot, use a graceful Talos shutdown and
Proxmox start instead of an in-guest reboot so QEMU recreates the virtual hardware.
Verify the existing guests remain operational throughout.

Disaster recovery is a separate, explicitly authorized operation: prepare verified
replacement storage, reinstall the pinned Talos version with the original protected
configuration/secrets, then bootstrap the replacement using
`talosctl ... bootstrap --recover-from <verified-snapshot>`. Never run this against
an established healthy cluster and never skip snapshot hash checking. Verify etcd,
controllers, credentials, ingress, and application configuration after restoration.
These commands document the recovery path; they are not evidence of a full restore
drill. Recheck the pinned client's `bootstrap --help` and the selected Talos
release's recovery documentation before a disaster-recovery exercise.
