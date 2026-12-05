# container-image Specification

## Purpose

Defines a reusable application image with a narrow, reviewed build context and runtime-supplied configuration. The image must remain safe to build and run with synthetic defaults and without household access.

## Requirements

### Requirement: The application image SHALL target the supported deployment platform
The published application image SHALL support Linux amd64, run as a non-root user, and contain only the runtime dependencies required to serve the application.

#### Scenario: Image starts in a container
- **WHEN** the image is started on a supported Linux amd64 container runtime
- **THEN** the application starts as a non-root user with the required runtime dependencies available

#### Scenario: Container receives a termination signal
- **WHEN** the container runtime requests graceful termination
- **THEN** the application stops accepting work and exits without requiring elevated privileges

### Requirement: The build context SHALL be an explicit reviewed allowlist
The image build SHALL include only reviewed application and build inputs using targeted build operations; private files, documentation, Git history, credentials, backups, logs, exports, and local artifacts SHALL be excluded.

#### Scenario: Build context contains an unlisted file
- **WHEN** an unlisted file is present in the repository
- **THEN** the build does not include that file in any image stage

#### Scenario: Required application input is added
- **WHEN** a new source or build input is needed
- **THEN** it is explicitly reviewed and allowed before the image build consumes it

### Requirement: Household configuration SHALL be supplied at runtime
The image SHALL contain only generic code and synthetic defaults; household-specific non-secret settings and credentials SHALL be supplied externally at runtime and SHALL NOT require rebuilding the image to change.

#### Scenario: Same image uses different runtime configurations
- **WHEN** the same image is started with two different valid synthetic configurations
- **THEN** each instance uses its supplied configuration without rebuilding

#### Scenario: Image is built without household access
- **WHEN** an image is built from a clean checkout
- **THEN** the build completes without household credentials, household network access, or household-specific defaults

### Requirement: The built image SHALL be exercised through its lifecycle
Image validation SHALL exercise synthetic startup, both health endpoints, required real-mode configuration validation, graceful shutdown, and restart without household access or credentials.

#### Scenario: Synthetic image starts and reports health
- **WHEN** the built image starts with synthetic configuration
- **THEN** the application starts and its `/health/live` and `/health/sources` endpoints respond successfully

#### Scenario: Required real-mode configuration is invalid
- **WHEN** the built image starts in real-data mode with invalid or missing required runtime settings
- **THEN** startup fails without contacting a household service

#### Scenario: Image is restarted after graceful shutdown
- **WHEN** the running image is gracefully stopped and restarted with valid synthetic configuration
- **THEN** the application starts again and its health endpoints respond successfully
