# observability-platform Specification

## Purpose

Defines an optional, shared, open-source telemetry backend on the private cluster for the dashboard and future applications. It covers retention, capacity, access and the separation between public templates and private deployment inputs.

## Requirements

### Requirement: The platform SHALL provide one vendor-neutral ingestion point
The platform SHALL accept OTLP logs, traces and metrics from in-cluster applications through a single cluster-internal endpoint. Applications SHALL depend only on standard OTLP settings, not on the backend that stores the data.

#### Scenario: New application onboarding
- **WHEN** another in-cluster application is configured with the platform's OTLP endpoint and its own service name
- **THEN** its logs, traces and metrics become queryable without changes to the storage backends

#### Scenario: Backend replacement
- **WHEN** a storage backend is replaced
- **THEN** applications keep the same OTLP endpoint configuration

### Requirement: Ingestion SHALL be bounded and protective
The ingestion layer SHALL limit its memory, batch exports, and retry with bounded queues. It SHALL drop data under sustained pressure instead of exhausting node resources. Before storage, it SHALL remove or reject attributes that are not on its allowlist and that are known to carry sensitive data.

#### Scenario: Storage backend down
- **WHEN** a storage backend is unavailable
- **THEN** the ingestion layer stays within its memory limit and keeps accepting data for other backends
- **AND** it reports dropped data through its own metrics

#### Scenario: Unexpected sensitive attribute
- **WHEN** an application sends a raw URL attribute, a client address or an authorization-like attribute
- **THEN** that attribute is removed before the data is stored
- **AND** reviewed sanitized URL diagnostics in internal log bodies are preserved

### Requirement: Every signal SHALL have explicit retention and a disk budget
Each storage backend SHALL enforce a configured time-based retention, and each SHALL run on persistent storage of an explicitly sized capacity. Retention SHALL be set explicitly for each backend; it SHALL NOT rely on product defaults.

Initial targets:
- Logs: 7 days.
- Traces: 3 days.
- Metrics: 14 days, with an additional size limit.

#### Scenario: Data older than retention
- **WHEN** stored logs, traces or metrics exceed their configured retention
- **THEN** the backend deletes them automatically

#### Scenario: Retention configuration review
- **WHEN** the deployment configuration is validated
- **THEN** every backend declares a retention period and a persistent volume size
- **AND** the combined volume sizes fit within the documented disk budget

### Requirement: Installation SHALL be gated on storage and capacity
The platform SHALL NOT be installed until persistent storage is available and the measured memory, CPU and disk headroom of existing workloads leaves room for the platform's requests and limits. The documented budget SHALL keep existing applications and the control plane schedulable.

#### Scenario: Insufficient headroom
- **WHEN** measured headroom is below the platform's documented requests plus a safety margin
- **THEN** installation stops and the operator is directed to add capacity or install fewer components

#### Scenario: Staged rollout
- **WHEN** the operator installs the platform
- **THEN** ingestion, logs and the query UI can be installed and verified before traces and metrics backends are added

### Requirement: Telemetry access SHALL be private and authenticated
The query interface SHALL be reachable only from the private network through the existing ingress boundary and SHALL require authentication. Storage and ingestion endpoints SHALL NOT be exposed outside the cluster.

#### Scenario: Ingestion endpoint exposure
- **WHEN** the platform is installed
- **THEN** the OTLP and storage endpoints are reachable only inside the cluster

#### Scenario: Unauthenticated query access
- **WHEN** a client on the private network opens the query interface without credentials
- **THEN** access is refused

### Requirement: Platform inputs SHALL follow the public and private split
Public repository content SHALL contain only pinned versions, generic defaults and placeholder examples. Hostnames, addresses, administrative credentials, capacity measurements and private dashboards SHALL remain in private deployment storage or Kubernetes Secrets.

#### Scenario: Public manifest review
- **WHEN** platform manifests or values files are added to the repository
- **THEN** they contain only placeholders for hostnames, credentials and household-specific sizing

### Requirement: Telemetry history SHALL be disposable
Loss of stored telemetry SHALL NOT affect application data or cluster recovery. Telemetry volumes SHALL be excluded from the required backup scope, and query dashboards and data-source definitions SHALL be reproducible from configuration.

#### Scenario: Telemetry volume lost
- **WHEN** a telemetry persistent volume is deleted or corrupted
- **THEN** the platform recovers with empty history after reinstallation
- **AND** dashboards and data sources are restored from configuration
