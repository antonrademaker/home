# application-telemetry Specification

## Purpose

Lets operators optionally observe the dashboard's logs, traces and metrics through a standard OpenTelemetry endpoint. Telemetry excludes credentials and household readings, limits URL diagnostics to internal log bodies, and cannot affect dashboard operation.

## Requirements

### Requirement: Telemetry export SHALL be opt-in through runtime configuration
The application SHALL export logs, traces and metrics only when an operator supplies an OpenTelemetry endpoint at runtime. Without one, it SHALL send no telemetry over the network and SHALL keep its existing console logging.

#### Scenario: No endpoint configured
- **WHEN** the application starts in synthetic or real-data mode with no OpenTelemetry endpoint setting
- **THEN** it serves the dashboard and writes console logs as before
- **AND** it opens no telemetry network connections

#### Scenario: Endpoint configured at runtime
- **WHEN** an operator supplies an OpenTelemetry endpoint, protocol and service name through runtime configuration
- **THEN** the same image exports logs, traces and metrics to that endpoint without being rebuilt

#### Scenario: Invalid endpoint
- **WHEN** the configured endpoint is malformed
- **THEN** startup reports a fixed diagnostic that names the telemetry setting without printing its value
- **AND** dashboard data serving is not blocked

### Requirement: Telemetry failures SHALL NOT affect dashboard operation
Export SHALL be asynchronous and bounded. When the telemetry backend is slow, unreachable or rejects data, the application SHALL drop telemetry rather than delay requests, polling or health responses, and SHALL NOT grow memory without bound.

#### Scenario: Backend unavailable
- **WHEN** the telemetry endpoint is unreachable for an extended period
- **THEN** dashboard requests, polling and both health endpoints keep their normal behaviour
- **AND** queued telemetry stays within a fixed limit

#### Scenario: Liveness independent of telemetry
- **WHEN** telemetry export fails
- **THEN** process liveness and data-source readiness are reported exactly as they would be without telemetry

### Requirement: Exported telemetry SHALL exclude credentials and household readings
Exported telemetry SHALL NOT contain credentials, tokens, URL user-info, queries or fragments, account or location settings, provider payloads, readings, prices or forecasts. Home Assistant hosts and entity identifiers SHALL appear only in the sanitized URLs permitted in internal log bodies.

#### Scenario: Synthetic forbidden values
- **WHEN** tests configure synthetic sentinel values for hosts, entity identifiers, credentials, URL user-info, queries, fragments and readings, and exercise success, failure and timeout paths
- **THEN** only the permitted hosts and entity identifiers appear, and only inside sanitized URLs in exported log bodies

#### Scenario: Upstream request span
- **WHEN** the application reads from Home Assistant over HTTP or websocket
- **THEN** the span records the fixed upstream service name, a fixed operation name, the energy area and the outcome
- **AND** it records no URL, host, entity identifier or response content

#### Scenario: Exception during a read
- **WHEN** an upstream read throws an exception
- **THEN** telemetry records a fixed error category
- **AND** it does not record the exception message or stack trace contents derived from upstream data

### Requirement: Internal URL diagnostics SHALL use sanitized log bodies
The dashboard SHALL emit sanitized dashboard and Home Assistant URLs in reviewed internal OTLP log messages only. Home Assistant hosts and entity IDs in reviewed paths SHALL be retained. Raw framework request messages SHALL NOT be forwarded. URL values SHALL NOT appear as structured tags, resource attributes or metric labels.

#### Scenario: Dashboard or Home Assistant request with URL diagnostics
- **WHEN** the dashboard emits a request diagnostic for a reviewed route or Home Assistant operation
- **THEN** the exported log body contains its scheme, host, optional port and reviewed path
- **AND** no user-info, query string, fragment or unrelated path is present

### Requirement: Polling SHALL be observable per energy area
The application SHALL emit metrics and spans for each poll of an energy area. These SHALL cover:
- poll duration;
- outcome: success, failure, timeout or invalid configuration;
- the age of the cached data.

Each signal SHALL be labelled only with the energy area and the outcome.

#### Scenario: Successful poll
- **WHEN** an energy area is polled successfully
- **THEN** a poll span and a duration measurement are emitted with that area and outcome `success`
- **AND** the area's data-age measurement reflects the newly cached data

#### Scenario: Failed or timed-out poll
- **WHEN** a poll fails or times out
- **THEN** the outcome is recorded as `failure` or `timeout` for that area
- **AND** the data-age measurement keeps growing until the next successful poll

### Requirement: Telemetry dimensions SHALL be low-cardinality
Metric labels and log labels used for indexing SHALL come only from fixed, enumerated values such as service, energy area, outcome, route template and status class. Unbounded values such as timestamps, identifiers, readings or user input SHALL NOT be used as metric or index labels.

#### Scenario: Metric label review
- **WHEN** the application's metric instruments are enumerated in tests
- **THEN** every label key belongs to the reviewed allowlist
- **AND** every label value comes from a bounded set

### Requirement: Routine noise SHALL be excluded from traces
Request tracing SHALL exclude health checks, static assets and real-time UI transport traffic. Dashboard page and API requests SHALL be traced using route templates only.

#### Scenario: Health probe
- **WHEN** Kubernetes probes `/health/live` or `/health/sources`
- **THEN** no request span is exported for the probe

#### Scenario: Dashboard request
- **WHEN** a browser requests the dashboard or `/api/dashboard`
- **THEN** a request span is exported with the route template and status code
- **AND** it includes no client address or query string
