# versioned-release Specification

## Purpose

Defines automated validation and versioned public image publication with traceable immutable digests. A release must pass application checks and the image privacy gate before it becomes available.

## Requirements

### Requirement: Pull-request validation SHALL use synthetic, isolated builds
Pull-request validation SHALL build and test the application without household credentials or home-network access and SHALL fail when required build or test checks fail.

#### Scenario: Pull request validation runs
- **WHEN** a pull request triggers CI
- **THEN** CI builds and tests using synthetic configuration without household secrets or home-network connectivity

#### Scenario: Required validation fails
- **WHEN** a required build or test check fails
- **THEN** CI reports failure and does not publish a release image

### Requirement: Release publication SHALL require successful validation and privacy inspection
The release workflow SHALL publish to the public container registry only after required tests and the image privacy gate have passed for the exact candidate image index and its bundled metadata, including a schema-valid, complete, privacy-compliant SBOM. Any separately attached metadata intended for publication SHALL be independently verified by digest.

#### Scenario: Candidate image passes all gates
- **WHEN** the image build, required tests, and privacy gate pass for the candidate
- **THEN** the workflow may publish that inspected image to the configured public registry

#### Scenario: Candidate image has not passed the privacy gate
- **WHEN** the image has not passed the privacy gate for its exact digest
- **THEN** the workflow does not publish or promote it

### Requirement: Manual release rehearsals SHALL be candidate-only
Manually dispatched release validation SHALL NOT publish to a registry, regardless of the public-release setting. The publication job SHALL require a version-tag push event in addition to successful validation and privacy inspection.

#### Scenario: Manual rehearsal passes validation
- **WHEN** a manually dispatched build, test, and privacy gate succeeds
- **THEN** the workflow may upload the accepted candidate and its evidence for non-public review but does not publish an image

#### Scenario: Publication is enabled during a manual rehearsal
- **WHEN** the public-release setting is enabled and a manually dispatched rehearsal succeeds
- **THEN** the publication job remains ineligible because the event is not a version-tag push

#### Scenario: SBOM changes after privacy validation
- **WHEN** the SBOM is modified after it has passed schema, inventory, and privacy validation
- **THEN** publication is blocked until the final SBOM and its containing image index pass validation and privacy inspection

### Requirement: Releases SHALL use versioned tags and an immutable deployment reference
Each release SHALL publish versioned release and source-revision tags and identify the inspected image by its immutable digest; deployment guidance SHALL NOT rely on a mutable `latest` tag.

#### Scenario: Versioned release is published
- **WHEN** a release is created after all required gates pass
- **THEN** the registry contains the versioned release tag and source-revision tag for the inspected image index digest and its verified metadata

#### Scenario: Release image is selected for deployment
- **WHEN** deployment instructions reference a published image
- **THEN** they identify the immutable digest rather than relying on a mutable tag

### Requirement: Release permissions and notices SHALL be scoped and preserved
Release automation SHALL use only the repository permissions needed for validation and registry publication, and published source/releases SHALL retain the required project license notices.

#### Scenario: CI runs without publishing
- **WHEN** pull-request validation runs
- **THEN** it does not receive registry publication permissions

#### Scenario: Public release is produced
- **WHEN** a versioned release is published
- **THEN** required license notices remain available with the released project
