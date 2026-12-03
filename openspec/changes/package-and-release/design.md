# Design

## Context

The repository contains a synthetic-mode application, but no Dockerfile or release workflow. The existing `.dockerignore` denies all build-context files until reviewed; `.gitignore` excludes private runtime configuration. The roadmap requires a Linux amd64 image, an explicit build-input allowlist, synthetic CI, an image privacy gate, and versioned public GHCR releases.

See [proposal.md](./proposal.md) and the capability contracts under `specs/`.

## Goals / Non-Goals

**Goals:**
- Keep the image reusable across runtime configurations and independent of household access.
- Make the image build inputs explicit and reviewable.
- Ensure the exact artifact inspected by the privacy gate is the artifact published.
- Separate pull-request validation from registry publication and scope write permissions to release jobs.

**Non-Goals:**
- Deploy releases to a cluster automatically.
- Include private runtime configuration, credentials, or household fixtures in the image.
- Select a specific scanner or image-inspection vendor before verifying its coverage of layers and attached metadata.

## Decisions

### Build one minimal image from reviewed inputs

Use a multi-stage Docker build targeting Linux amd64. Keep the final stage limited to runtime dependencies, run as non-root, and use explicit `COPY` operations. Replace the current deny-all `.dockerignore` only with a reviewed allowlist of required application/build inputs; do not broaden the context to the repository.

**Alternative considered:** Copy the full repository into the build and rely on later cleanup. Rejected because excluded files can enter intermediate or final layers and a later deletion does not remove them from image history.

### Keep runtime configuration outside the image

Include generic application code and synthetic defaults only. Supply non-secret configuration and credentials through runtime configuration and the deployment's secret mechanism, respectively. Test multiple synthetic configurations against the same built image.

**Alternative considered:** Bake deployment settings into build arguments or image files. Rejected because image layers and build metadata can persist those values and would require separate images per deployment.

### Inspect the complete candidate before public publication

Build a candidate once and bundle its image, provenance, and SBOM manifests in a content-addressed OCI image index. Inspect the index and all referenced image layers, image configuration/history/labels, frontend assets, and metadata. Also inspect any separately attached metadata that will be published; fail closed if its complete set cannot be identified and verified. The privacy job must also review the allowlist and run synthetic forbidden-value tests. Publish only the inspected index digest and verified metadata; do not rebuild or mutate them between inspection and publication.

The index digest binds its referenced manifests and their contents. A separate OCI referrer is not bound by the subject image or index digest, so verify its own digest and promotion independently. Select tooling only if it preserves the index, its referenced artifacts, and any intended referrers through publication. If it cannot, block publication rather than publishing an incomplete or uninspected bundle.

**Alternative considered:** Publish first, then scan the public tag. Rejected because a failed inspection would already have exposed the candidate publicly.

### Fail closed and keep diagnostics safe

Treat missing inspection results, scanner errors, and forbidden-value findings as release blockers. CI may report the failed check and artifact reference, but must not print matched secret or personal values. Use only synthetic forbidden values in tests.

**Alternative considered:** Make privacy checks advisory or print matches for debugging. Rejected because it weakens the publication boundary and may leak the very data the gate is intended to protect.

### Separate validation and publication permissions

Pull-request CI builds and tests without registry write access, household credentials, or home-network connectivity. Publish only when a version tag is created; the release job adds both the version and source-revision tags to the inspected public GHCR digest. Deployment instructions use the immutable digest, not a mutable `latest` tag.

**Alternative considered:** Grant package-write permissions to every workflow run. Rejected because routine validation does not need publication authority.

**Alternative considered:** Publish through a manually dispatched workflow. Rejected in favor of version tags as the explicit release boundary, with pull-request validation remaining separate.

### Defer tool selection to a bounded coverage check

Select build, inspection, and metadata tooling during implementation only after verifying that the chosen path can inspect all shipped layers and attached provenance/SBOM without printing sensitive matches. Keep the workflow requirements independent of a particular scanner or registry client.

## Risks / Trade-offs

- [The existing application may not meet the packaging prerequisite] → Verify that it builds and runs in synthetic mode without household access; keep image and release tasks blocked if this prerequisite fails.
- [A tool may scan the filesystem but miss image history or attached metadata] → Validate its coverage against synthetic forbidden fixtures in each required artifact surface before relying on it.
- [OCI promotion may alter or omit the index or metadata] → Verify the inspected index and all intended metadata digests through promotion; block publication if preservation cannot be established.
- [A broad Docker context may include excluded local files] → Preserve deny-by-default behavior until each required build input is reviewed and explicitly allowed.
- [A public image tag is mutable] → Record and deploy the immutable digest; use tags for discovery only.

## Migration Plan

No existing image or release pipeline needs migration. After verifying the existing synthetic application, build and test a candidate locally, then wire pull-request validation and the privacy gate. Enable public publication only after synthetic forbidden-value tests pass for every inspected surface and the release job proves it publishes the inspected digest. Roll back by selecting a prior known-good digest; do not overwrite or rebuild a released digest.

## Open Questions

- Which build and inspection tools provide verified coverage of OCI layers, image configuration/history, frontend assets, and attached provenance/SBOM while keeping diagnostics safe?
