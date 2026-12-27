# local-orchestration Specification

## Purpose

Gives contributors a one-command local environment that runs the dashboard with synthetic data and shows its logs, traces and metrics. It requires no household access and adds nothing to published artifacts.

## Requirements

### Requirement: The local environment SHALL run the dashboard with synthetic data
A development orchestration entry point SHALL start the dashboard in synthetic mode with telemetry export directed to a local viewer. It SHALL NOT require Home Assistant connectivity, household credentials or household-specific settings.

#### Scenario: Fresh clone
- **WHEN** a contributor with the documented prerequisites starts the local environment from a fresh clone
- **THEN** the dashboard runs with synthetic data
- **AND** its logs, traces and metrics are visible in the local viewer

#### Scenario: No household access
- **WHEN** the local environment runs on a machine without access to a household network
- **THEN** the dashboard and the telemetry viewer work normally

### Requirement: Real-data local runs SHALL use private developer configuration
When a contributor opts into real-data mode locally, connection settings and credentials SHALL come from private, untracked developer configuration. Tracked files SHALL contain no household values or defaults.

#### Scenario: Opting into real data
- **WHEN** a contributor supplies Home Assistant settings through local secret storage or untracked configuration
- **THEN** the local environment passes them to the dashboard at runtime
- **AND** no tracked file changes

### Requirement: Development orchestration SHALL stay out of published artifacts
The orchestration project and its local state SHALL be excluded from the image build context and the published image. Local telemetry data SHALL be stored only on the developer machine and SHALL be disposable.

#### Scenario: Image build after adding orchestration
- **WHEN** the release image is built and inspected by the privacy gate
- **THEN** no orchestration project files, local telemetry stores or developer configuration are present in the build context or image layers

#### Scenario: CI without containers or credentials
- **WHEN** CI validates the repository
- **THEN** the orchestration project builds or is validated without starting containers, contacting a household or requiring credentials
