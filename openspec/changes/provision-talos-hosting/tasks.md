# Tasks

## 1. Preflight and private inputs

- [x] 1.1 Recheck authorized Proxmox target, capacity, existing guest identity, and recent backup logs/archive integrity; record private evidence and verify no existing guest settings change. Distinguish archive validation from a full restore test.
- [x] 1.2 Establish an available guest ID and separate stable private node and ingress addresses using DHCP/reservation evidence plus network checks; record ownership and allocation privately and stop on ambiguous/conflicting allocation.
- [x] 1.3 Select supported stable Talos/Kubernetes and tool versions from official compatibility/release documentation; download verified clients/images, record checksums and image schematic, and verify client versions without changing global contexts.
- [x] 1.4 Prepare access-restricted ignored configuration/credential directories and sanitized public input templates; verify Git/build exclusions and that examples contain no household values.

## 2. Guest and cluster bootstrap

- [x] 2.1 Add parameterized provisioning tooling with separate inspect/create/verify operations; verify synthetic missing-input and occupied-ID cases stop safely, document usage, and preserve explicit ownership checks on retries.
- [x] 2.2 Create only the new Talos guest with the approved private allocation, fixed memory, supported CPU/disk/network settings, and verified image; verify its recorded configuration and that existing guests remain operational.
- [x] 2.3 Generate protected machine secrets/configuration and bootstrap the single control plane with workload scheduling enabled; verify node Ready, system pod health, and etcd health, and document bootstrap-once/retry behavior.
- [x] 2.4 Configure authenticated Talos/Kubernetes access and node-scoped private-network restrictions; verify intended API access, rejection without credentials, IPv4/IPv6 rules and listeners, and unchanged unrelated guest/network policy. Record any unavailable external test path explicitly.
- [x] 2.5 Add sanitized bootstrap/firewall examples and administrative runbook commands; validate example configuration using the pinned tools with synthetic inputs and review outputs for private-data leakage.

## 3. Ingress and certificate controllers

- [x] 3.1 Install pinned MetalLB with a private single-address pool and layer-2 advertisement, then pinned Traefik with a LoadBalancer Service using that address and a disabled public admin dashboard. Scope MetalLB speaker privileges to its namespace; verify Traefik non-root/minimal permissions, address advertisement, forwarding/firewall behavior, and no backend administrative exposure. Document chart values and rollback.
- [x] 3.2 Install pinned compatible cert-manager controllers and verify all controller/webhook readiness; document that production issuer credentials, certificate issuance, and DNS changes are not completed by this task.
- [x] 3.3 Deploy a disposable synthetic workload with explicit resource limits and a private ingress test route; verify scheduling, cluster DNS, Service access, and the expected ingress response using a synthetic Host header. Document reproducible verification and keep real application data out of the test.

## 4. Recovery and handoff

- [x] 4.1 Export an initial consistent etcd snapshot, verify integrity with supported tooling, and retain protected machine configuration/secrets and version metadata outside the VM; document restore commands and distinguish this baseline from unfinished encrypted offsite automation/full restore testing.
- [x] 4.2 Reboot only the new guest and verify node, controllers, and synthetic ingress recover while existing guests remain running; record resource usage and remove disposable validation resources after checks pass.
- [x] 4.3 Inspect existing backup/scheduling/notification mechanisms without printing credentials or modifying jobs; record the reuse recommendation and gaps privately, with unattended maintenance explicitly disabled until its separate acceptance checks pass.
- [x] 4.4 Update public runbook/roadmap and private deployment evidence only for fully verified hosting tasks; validate the OpenSpec change, check public files for private identifiers, and document remaining application release, DNS/TLS, backup automation, and restore-test work.
