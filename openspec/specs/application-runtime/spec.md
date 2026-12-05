# application-runtime Specification

## Purpose

Defines a safe, runnable application boundary for synthetic development and read-only access to configured energy data. It keeps provider credentials and household configuration out of the browser and makes upstream failures visible without taking down the dashboard.

## Requirements

### Requirement: The application SHALL run in synthetic mode without household access
The application SHALL provide synthetic data suitable for running and testing the dashboard without Home Assistant connectivity, household credentials, or household-specific defaults.

#### Scenario: Fresh checkout uses synthetic data
- **WHEN** a developer starts the application without real-data configuration or credentials
- **THEN** the application runs using synthetic data and does not contact a household network

#### Scenario: Synthetic scenarios exercise exceptional data
- **WHEN** a developer selects a supported synthetic scenario
- **THEN** the application can present normal, negative-price, missing, stale, charging, and upstream-outage data

### Requirement: Real-data mode SHALL validate runtime configuration
The application SHALL require its configured Home Assistant connection details and credentials at runtime and SHALL report missing or invalid required settings rather than substituting embedded household values.

#### Scenario: Required setting is absent
- **WHEN** real-data mode starts without a required connection setting or credential
- **THEN** startup reports which setting is invalid or missing without exposing credential values

#### Scenario: Runtime configuration changes
- **WHEN** an operator supplies different valid settings at runtime
- **THEN** the same application build uses those settings without requiring a rebuild

### Requirement: Provider access SHALL remain server-side and read-only
The application SHALL access Home Assistant only from its server-side boundary, expose only the dashboard data required by clients, and SHALL NOT expose device-control routes.

#### Scenario: Browser requests dashboard data
- **WHEN** a browser requests dashboard data
- **THEN** the response contains only the required normalized readings and no credentials or unrelated provider payloads

#### Scenario: A control action is requested
- **WHEN** a client attempts to invoke a device-control operation through the application
- **THEN** the application provides no such route or operation

### Requirement: Upstream failures SHALL degrade independently
The application SHALL make cached readings and their age available when an upstream source is unavailable, and a failure in one data area SHALL NOT prevent available data from other areas being served.

#### Scenario: Upstream source is unavailable
- **WHEN** Home Assistant cannot provide a requested reading
- **THEN** the application serves its last-known reading with an explicit stale or unavailable indication and age when a cached value exists

#### Scenario: One data area fails
- **WHEN** one category of readings fails while other categories are available
- **THEN** the available categories remain usable and the failed category is identified as unavailable

### Requirement: Health and logs SHALL distinguish application health from upstream health
The application SHALL report process liveness separately from data-source readiness and SHALL log actionable failures without credentials or unrelated provider payloads.

#### Scenario: Home Assistant is unavailable
- **WHEN** the application process is functioning but Home Assistant is unavailable
- **THEN** liveness remains healthy, upstream availability is reported separately, and logs contain no credential values or full provider payloads
