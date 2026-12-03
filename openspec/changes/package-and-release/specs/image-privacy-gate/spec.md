# Spec Delta

## Purpose

Prevents publication of images or attached metadata that contain secrets or private configuration. The gate checks the complete shipped artifact and demonstrates detection using synthetic forbidden values.

## ADDED Requirements

### Requirement: The gate SHALL inspect all shipped image content and metadata
Before publication, the gate SHALL inspect every shipped image layer, image configuration and history, labels, frontend assets, and attached provenance or SBOM metadata for credentials, personal configuration, and local paths.

#### Scenario: An image contains a forbidden value in a layer
- **WHEN** a shipped layer contains a forbidden credential or private configuration value
- **THEN** the gate fails the image and does not permit publication

#### Scenario: Metadata or frontend assets contain a forbidden value
- **WHEN** image metadata, frontend assets, provenance, or SBOM contains a forbidden value
- **THEN** the gate fails the image and does not permit publication

### Requirement: Privacy checks SHALL cover more than known secrets
The gate SHALL review the explicit build-input allowlist and check for personal or household-specific configuration in addition to using secret-detection tools; only deliberately public project or revision identifiers may be allowed in image metadata.

#### Scenario: Build-input allowlist changes
- **WHEN** the set of inputs available to an image build changes
- **THEN** the allowlist is reviewed as part of the gate before publication can proceed

#### Scenario: Metadata contains a non-public identity or path
- **WHEN** image metadata contains personal author/contact details or a local machine path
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
