# image-privacy-gate Specification

## Purpose

Prevents publication of images or attached metadata that contain secrets or private configuration. The gate checks the complete shipped artifact and demonstrates detection using synthetic forbidden values.

## Requirements

### Requirement: The gate SHALL inspect all shipped image content and metadata
Before publication, the gate SHALL inspect every shipped image layer, image configuration and history, labels, frontend assets, and attached provenance or SBOM metadata. The project's privacy claim SHALL cover only information introduced by this project; information already present in third-party or base-image layers SHALL NOT be attributed to this project. Project-built layers and project-generated metadata SHALL be checked for credentials, personal configuration, and local paths.

#### Scenario: A project-built layer contains a forbidden value
- **WHEN** a layer built by this project contains a forbidden credential or private configuration value
- **THEN** the gate fails the image and does not permit publication

#### Scenario: Metadata or frontend assets contain a forbidden value
- **WHEN** project-generated image metadata, frontend assets, provenance, or SBOM contains a forbidden value
- **THEN** the gate fails the image and does not permit publication

### Requirement: The gate SHALL review build inputs and detect private configuration
The gate SHALL review the explicit build-input allowlist and check for personal or household-specific configuration in addition to using secret-detection tools.

#### Scenario: Build-input allowlist changes
- **WHEN** the set of inputs available to an image build changes
- **THEN** the allowlist is reviewed as part of the gate before publication can proceed

### Requirement: Generated SBOMs SHALL be privacy-filtered and complete
The project-generated SBOM SHALL omit personal author/contact details and local machine paths. It SHALL retain component identity, versions/package URLs, checksums, license data/notices, and provenance needed for a complete and valid inventory.

#### Scenario: Generated SBOM contains an upstream personal contact field
- **WHEN** the upstream component data contains a personal author/contact field or local path
- **THEN** normalization removes that field from the project-generated SBOM while retaining the component identity, license data, and provenance needed for a complete inventory

#### Scenario: SBOM normalization loses required information
- **WHEN** the normalized SBOM is invalid, incomplete, or cannot be verified against its source inventory
- **THEN** the gate blocks publication and reports the failure without printing sensitive values

### Requirement: Image configuration metadata SHALL restrict identities and paths
Image configuration, history, and labels SHALL contain only deliberately public project or revision identifiers and SHALL exclude personal author/contact details and local machine paths.

#### Scenario: Other generated metadata contains a non-public identity or path
- **WHEN** project-generated image configuration, history, or labels contain personal author/contact details or a local machine path
- **THEN** the gate fails unless the value is an explicitly permitted public project or revision identifier

### Requirement: Synthetic fixtures SHALL prove forbidden-value detection
The gate SHALL include synthetic forbidden-value tests that demonstrate detection of private-file or embedded-configuration leakage without placing real household values or credentials in CI.

#### Scenario: Synthetic forbidden value is copied into an image
- **WHEN** a test build intentionally includes a synthetic forbidden value
- **THEN** the privacy gate detects it and fails that test build

#### Scenario: CI runs privacy tests
- **WHEN** the privacy workflow runs
- **THEN** it uses only synthetic forbidden values and does not require household credentials or network access

### Requirement: Privacy failures SHALL block publication safely
The release workflow SHALL fail closed when any privacy inspection fails or cannot complete, SHALL NOT print sensitive matches, and SHALL publish only the exact immutable digest that passed inspection.

#### Scenario: Inspection fails or is unavailable
- **WHEN** a required inspection reports a violation or cannot produce a result
- **THEN** publication is blocked and diagnostics omit the sensitive value

#### Scenario: A different image digest is selected for publication
- **WHEN** the candidate digest differs from the digest that passed inspection
- **THEN** publication is blocked until that exact candidate is inspected successfully

### Requirement: The release index SHALL bind the inspected image and metadata
The release candidate SHALL be a content-addressed OCI image index that references the application image, provenance, and SBOM. The gate SHALL inspect the index and every referenced artifact and verify that the same index and its contents are preserved for publication. Separately attached metadata intended for publication SHALL be inventoried and verified by its own digest.

#### Scenario: Bundled metadata changes after inspection
- **WHEN** a bundled provenance or SBOM artifact changes after the index has passed inspection
- **THEN** the changed index SHALL NOT be published without a new successful inspection

#### Scenario: Separate metadata cannot be verified
- **WHEN** separately attached metadata intended for publication cannot be fully inventoried, inspected, or preserved by digest
- **THEN** publication SHALL be blocked
