# talos-hosting Specification

## Purpose

Provide a reproducible private Kubernetes host for container workloads while protecting existing guests and keeping deployment-specific inputs outside public artifacts.

## Requirements

### Requirement: Provision only an explicitly identified new guest
Provisioning SHALL require private target inputs and verify capacity, backup status, guest identity, and address allocation before creating resources. It MUST NOT overwrite existing guest disks or alter unrelated guest configurations.

#### Scenario: An identifier is already occupied
- **WHEN** the requested guest identifier exists without matching recorded ownership
- **THEN** provisioning stops before modifying that guest or its disks

#### Scenario: Address allocation cannot be established
- **WHEN** the address is not reserved or confirmed outside the DHCP allocation range
- **THEN** provisioning does not assign that address solely because a ping received no response

#### Scenario: Preflight passes
- **WHEN** private inputs are validated and recent backup evidence is verified
- **THEN** a separate guest is created within the approved resource budget and existing guests remain operational

### Requirement: Deployment inputs remain private
Public templates SHALL contain generic placeholders only. Generated machine secrets, administrative credentials, actual addresses, and operational evidence MUST remain outside version control and image inputs, with local access restrictions applied to credential files.

#### Scenario: Configuration is generated
- **WHEN** the operator generates the cluster configuration
- **THEN** sensitive outputs are written to verified ignored private storage without printing their contents

### Requirement: Single-node workloads are schedulable
The cluster SHALL provide a healthy control plane and allow ordinary workloads on its single node. Cluster DNS and pod-to-service networking MUST function with compatible pinned platform versions.

#### Scenario: A synthetic workload is submitted
- **WHEN** a generic test Deployment and Service are created
- **THEN** the pod becomes Ready on the control-plane node and resolves and reaches its service through cluster DNS

### Requirement: Administration is authenticated and network-restricted
Node and Kubernetes administration SHALL require client credentials and be limited to the configured private administration network. Network restrictions MUST account for IPv4 and IPv6 and preserve required cluster traffic.

#### Scenario: Credentials are absent
- **WHEN** an unauthenticated client requests administrative operations
- **THEN** administration is rejected

#### Scenario: Provisioned node is inspected
- **WHEN** management listeners and firewall policy are checked
- **THEN** no public administration path or unintended IPv6 bypass is configured, and no SSH service is required on the node

### Requirement: Private ingress has explicit exposure
The host SHALL run a maintained ingress controller with a documented stable private endpoint. A synthetic route MUST be reachable from the permitted network without exposing backend administrative services. Certificate-management controllers SHALL be healthy without assuming that a production certificate has been issued.

#### Scenario: A synthetic route is installed
- **WHEN** a client on the allowed network supplies the test route's hostname
- **THEN** ingress returns the expected synthetic response through the documented private endpoint

#### Scenario: Certificate controllers are installed
- **WHEN** controller health and webhook readiness are checked
- **THEN** all are ready and the runbook identifies DNS-01 credentials and production issuance as separate unfinished work

### Requirement: Hosting recovers after a node reboot
The cluster SHALL return to healthy operation following a controlled guest reboot without restarting unrelated guests. The hosting handoff MUST include an initial verified etcd snapshot, protected recovery configuration, and a documented restore procedure with untested recovery steps explicitly identified.

#### Scenario: The guest reboots
- **WHEN** the operator requests a controlled reboot of the new node
- **THEN** the node, system controllers, and synthetic ingress recover, and unrelated guests remain running

#### Scenario: Initial snapshot is created
- **WHEN** a consistent etcd snapshot is exported
- **THEN** its integrity is checked with a supported method and private recovery configuration and version metadata are retained independently of the VM

### Requirement: Repeated provisioning is safe
Provisioning tooling SHALL distinguish read-only inspection, creation, and verification. Repeating creation against recorded resources MUST reuse verified matching resources or stop safely; it MUST NOT reset, rebootstrap, or delete an established cluster implicitly.

#### Scenario: An operator repeats setup
- **WHEN** the cluster already exists
- **THEN** tools verify ownership/state before proceeding and do not repeat destructive initialization

### Requirement: Maintenance automation remains separately controlled
Hosting setup SHALL inspect existing backup and scheduling mechanisms without changing existing jobs. It MUST document a reuse recommendation and MUST NOT enable unattended upgrades or alter backup retention as a side effect of provisioning.

#### Scenario: Existing scheduling is inspected
- **WHEN** the hosting setup identifies a potential maintenance runner
- **THEN** the handoff records its suitability and remaining gaps privately, while existing jobs and retention remain unchanged
