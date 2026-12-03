# Proposal

## Why

The project intends to publish a reusable container image and versioned releases, but currently has no application image or release pipeline. Defining the build boundary, privacy gate, and publication behavior before adding those mechanisms reduces the risk of household configuration or personal data entering public images, metadata, or CI output.

## What Changes

- Specify reproducible Linux amd64 image builds with a non-root runtime, targeted build inputs, and runtime-supplied configuration.
- Require an explicit `.dockerignore` allowlist and image-level privacy checks, including layers, metadata, frontend assets, and attached provenance/SBOM.
- Define CI validation and versioned public GHCR releases that publish only the immutable image index and bundled metadata that passed the privacy gate.
- Require synthetic forbidden-value tests and preserve license notices while keeping personal author/contact details and local paths out of public image metadata.

## Capabilities

### New Capabilities
- `container-image`: Reproducible, minimal application image and reviewed build-input/configuration boundary.
- `image-privacy-gate`: Comprehensive privacy inspection that blocks publication on leaks and validates detection with synthetic fixtures.
- `versioned-release`: CI validation and versioned public GHCR publication of inspected immutable image digests, with release and license documentation.

### Modified Capabilities

None.

## Impact

- Adds a multi-stage Dockerfile, explicit `.dockerignore` allowlist, image test workflow, and release workflow.
- Adds image layer/config/history/label, frontend bundle, provenance/SBOM, and synthetic forbidden-value checks.
- Adds GitHub Actions permissions, GHCR publication, version/tag conventions, and license/release documentation.
- Requires application source and runtime configuration boundaries from the application/data work; no household credentials, mappings, or settings are required for image builds or CI.
