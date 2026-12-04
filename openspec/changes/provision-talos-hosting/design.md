# Design

## Context

See [proposal.md](proposal.md) for scope. The repository has an ASP.NET Core/Blazor application and independent application, packaging, and mobile-support changes. No hosting assets or Talos CLI were found during initial inspection. The container publication gate has not been implemented. Existing private planning approves a single Talos VM and authenticated administration from the home network.

Read-only target inspection confirmed a running Proxmox installation and available capacity; actual inventory, candidate guest ID, and backup paths are recorded only in `.private/`. Backup files were observed, but full integrity/restore verification and address reservation remain implementation preflight checks. Public templates cannot embed these findings.

## Goals / Non-Goals

**Goals:** establish the usable hosting foundation and leave reproducible instructions, protected recovery material, and verifiable evidence. Keep provisioning separate from application development.

**Non-Goals:** publish or deploy the real dashboard image; configure DNS provider credentials or production TLS; enable overnight update/backup automation; perform a full disaster-recovery drill; change existing guest resources, router configuration, or host-wide firewall policy. These remain explicit roadmap work rather than silently being marked complete.

## Decisions

### Use one Talos VM and platform-native tooling

Use the approved private resource allocation, host CPU passthrough, fixed memory, virtio networking, and disk/firmware settings verified against the selected Talos release's Proxmox guide. Generate an Image Factory image with only needed extensions, including QEMU guest agent if enabled in Proxmox. Pin stable Talos, Kubernetes, CLI, chart, and controller versions after checking compatibility and download integrity. Do not select preview releases or assume a previously researched version is current.

Use `talosctl` for the node and `kubectl` for workloads. Enable scheduling on the control-plane node using the selected release's schema. Start with the supported default CNI; do not introduce a more complex network plugin without a requirement. An additional worker VM would add overhead without physical resilience, so it is excluded.

### Keep all identity and secrets in private inputs

Public provisioning assets under an infrastructure directory accept validated parameters; public examples use documentation-only values. Actual inputs, generated machine config, talosconfig, kubeconfig, downloaded tools, and evidence live under ignored private storage. Restrict credential-file access before generating secrets. Use explicit kubeconfig/context on every cluster command. Preserve cluster secrets outside the guest; do not merge credentials into an unrelated default context.

Use checksummed official downloads and executable paths specific to this task. Avoid adding global PATH entries or installing tools on the Proxmox host merely for convenience. Public scripts report stages and resource ownership, not tokens or complete configuration.

### Validate allocation rather than guessing

Re-read guest inventory and storage before mutations. Choose a free guest ID and record ownership. Verify DHCP allocation/reservation information through an authorized router/source; ping/ARP checks supplement but do not prove availability. A provisional DHCP boot may discover the guest, but stable cluster endpoints must be established before bootstrap. If reservation data cannot be inspected, request only the missing allocation detail.

Inspect the latest existing backup log and archive integrity using a non-destructive method. Do not call a backup proven restorable without a restore exercise. Do not modify the existing guest or backup configuration. Provisioning retries stop on mismatched guest identity or disk ownership. Rebootstrap/reset and deletion require explicit destructive-recovery intent and are not ordinary retries.

### Expose ingress on a separate private address

Use pinned MetalLB in layer-2 mode with a privately configured single-address pool and an L2Advertisement. Reserve this ingress address separately from the Talos node address; verify both allocations against DHCP and existing devices before use. The ingress address belongs to a Kubernetes LoadBalancer Service, not to an application pod or a second VM. Use a pinned maintained Traefik Helm chart with one replica and HTTP/HTTPS exposed through that Service. Disable the public dashboard/admin endpoint. Verify compatibility with the bridge, CNI, Talos firewall, and selected releases before installation.

Scope any MetalLB speaker host-network/admission privileges to its dedicated namespace. Keep Traefik non-root with minimal capabilities and no Talos/Kubernetes administrator credential. Do not weaken the workload namespace's policy. Synthetic testing uses an example hostname in the HTTP Host header at the ingress address without changing household DNS. Verify service forwarding restrictions as well as node listeners; do not assume a node firewall alone protects all forwarded traffic.

Install cert-manager controllers and verify webhook readiness, but create no production issuer or certificate. The later TLS work supplies DNS-01 credentials and verifies private Safari access. Public port forwarding is unnecessary and must not be added.

### Restrict the node without changing unrelated guests

Apply node-scoped Talos ingress firewall policy for management and ingress, with required loopback/node/pod/service traffic preserved. Validate rule semantics against the selected release, including IPv6 behavior. Avoid toggling global Proxmox firewall settings, since that could affect existing guests. Check policy and listeners, authenticated access, rejected unauthenticated access, and any reachable non-allowed test path. Report router/WAN paths that cannot be externally tested rather than asserting complete internet isolation.

### Verify with a disposable synthetic workload

Use a small pinned public test image containing no household data, with requests/limits and no unnecessary API token. Verify pod readiness, DNS, Service access, and ingress response. Capture resource baselines and reboot the new guest once; verify all components recover and the existing guest remains running. Remove disposable validation resources afterward. The application's eventual image still requires BUILD-07 before publication or deployment.

Export and verify an initial etcd snapshot with supported tooling, store it privately outside the VM, and document encryption/offsite-backup handoff. This establishes a recovery prerequisite, not completed offsite retention or restore testing. Inspect existing timers/job names and upload tooling without exposing credential contents; record reuse options for the separate maintenance implementation.

## Risks / Trade-offs

- [Single-node upgrades interrupt all hosted workloads] → Explicitly test reboot recovery; retain the agreed overnight-maintenance policy for later automation.
- [Incorrect static address conflicts with another device] → Require reservation/range evidence before stable assignment, plus network probes.
- [Generated Talos configuration contains secrets] → Restrict file ACLs, verify ignore rules, and publish only templates.
- [Guest changes affect existing services] → Limit mutation targets to verified new resources; do not alter global firewall or backup jobs.
- [LAN address advertisements and forwarding introduce additional exposure] → Limit MetalLB to the verified private address and intended interface; scope speaker privileges and verify actual ingress access and firewall behavior.
- [Snapshot exists but recovery has not been rehearsed] → Verify snapshot integrity now and explicitly retain full recovery testing as unfinished OPS-04 work.

## Migration Plan

1. Revalidate backup, capacity, identity, network allocation, and supported versions.
2. Prepare private inputs/tools and reviewed public provisioning assets.
3. Create and boot only the new VM; apply configuration and bootstrap once.
4. Verify authenticated APIs, scheduling, cluster DNS, and firewall behavior.
5. Install ingress and certificate controllers; run synthetic end-to-end checks.
6. Export a verified snapshot and exercise a controlled reboot.
7. Leave the host running, clean up validation resources, and record outstanding application/TLS/maintenance tasks.

On failure, preserve diagnostics privately and leave the existing guests untouched. Stop the new guest if necessary; do not automatically delete its disks or reset its cluster. Removal/rebuild needs explicit target verification and recovery intent.

## Open Questions

- Exact compatible release/chart versions and artifact checksums, resolved during preflight.
- Private IP reservation/range evidence and existing maintenance tooling suitability, resolved through read-only inspection or a targeted user question if unavailable.

## Sources

- [Talos Proxmox guidance](https://docs.siderolabs.com/talos/v1.14/platform-specific-installations/virtualized-platforms/proxmox) — recheck against the selected supported release.
- [Talos requirements](https://docs.siderolabs.com/talos/v1.14/getting-started/system-requirements).
- [MetalLB configuration](https://metallb.io/configuration/) — address pools and layer-2 advertisements.
- [Talos upgrades and rollback](https://docs.siderolabs.com/talos/v1.14/configure-your-talos-cluster/lifecycle-management/upgrading-talos).
