# Proposal

## Why

The dashboard needs a private Kubernetes hosting environment. Provision a separate Talos VM and verify the cluster foundation without coupling host setup to the unfinished container release pipeline or modifying existing workloads.

## What Changes

- Add parameterized provisioning instructions/scripts and sanitized configuration templates for a single-node Talos Kubernetes cluster on Proxmox.
- Provision the authorized target from private inputs after verifying capacity, backup status, and address availability; keep existing guests unchanged.
- Enable application scheduling on the control plane, establish certificate-authenticated administration, and restrict management and ingress traffic to the configured private network.
- Install a maintained ingress controller with an explicit exposure mechanism and install cert-manager's controllers, ready for a separate DNS/certificate setup step.
- Validate cluster health, synthetic workload networking, reboot recovery, and a readable initial etcd snapshot; retain operational evidence and credentials privately.
- Inspect existing maintenance/backup tooling for reuse and document the handoff; automatic upgrades and offsite backup automation remain later work.

## Capabilities

### New Capabilities

- `talos-hosting`: Reproducible, privately configured Kubernetes hosting with isolated provisioning, authenticated administration, explicit ingress exposure, and verified recovery prerequisites.

### Modified Capabilities

None.

## Impact

Adds infrastructure templates, a hosting runbook, and private deployment artifacts. During implementation it creates a new VM and cluster resources on the authorized Proxmox target. It does not publish an application image, deploy household application data, change DNS/router settings, or enable unattended maintenance. Existing source changes and other OpenSpec changes remain separate. No household identifiers, addresses, credentials, or live readings enter public files or build inputs.
