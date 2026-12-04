# Tasks

## 1. Image build and input boundary

- [x] 1.1 Verify the application/data implementation can build and run in synthetic mode without household access; if it is not ready, defer packaging and record the blocking prerequisite.
- [x] 1.2 Add a multi-stage Linux amd64 Dockerfile with a non-root runtime and graceful shutdown; verify the image builds and starts as the intended user on the target platform.
- [x] 1.3 Replace the deny-all Docker context with a reviewed explicit allowlist and targeted COPY operations; verify unlisted private, documentation, Git, backup, log, and local files are absent from every image stage.
- [x] 1.4 Verify the same image accepts two distinct synthetic runtime configurations without rebuilding and does not require network or credentials; document local build/run and configuration inputs with placeholders.
- [x] 1.5 Exercise the built image's synthetic startup, `/health/live` and `/health/sources` endpoints, invalid real-mode startup configuration, graceful shutdown, and restart using only synthetic configuration and no household access.

## 2. CI and image privacy gate

- [x] 2.1 Add pull-request CI for tests and image builds using synthetic configuration, no household network or credentials, and no registry write permission; verify a failing check blocks CI success.
- [x] 2.2 Select build, SBOM-normalization, and inspection tooling only after verifying it can preserve an OCI image index bundling the image, provenance, and SBOM; normalize the SBOM without personal contact fields or local paths while preserving a complete component inventory; and inspect OCI layers, image config/history/labels, frontend assets, and all intended metadata. Record coverage and safe diagnostic behavior.
- [x] 2.3 Implement the BUILD-07 privacy gate over the complete candidate and reviewed build-input allowlist; scope findings to information introduced by this project, verify the normalized SBOM is schema-valid and inventory-complete, and ensure checks fail closed without printing sensitive matches.
- [x] 2.4 Add synthetic forbidden-value tests for project-built layers, metadata, frontend assets, and attached provenance/SBOM. Verify forbidden values fail when present in project-generated outputs, and synthetic upstream personal contact fields are removed from the SBOM without dropping component, license, checksum, or provenance data.
- [x] 2.5 Verify the inspected index and its referenced artifacts remain unchanged through the gate and promotion; inventory and verify any separate intended metadata by digest. Block publication on missing inspection results, failures, omitted artifacts, or digest changes; document the gate's inputs, outputs, and recovery process.
- [x] 2.6 Normalize the generated SBOM deterministically: omit personal author/contact fields and local paths while preserving a complete component inventory, required license data/notices, checksums, and provenance. Validate its schema and compare source and normalized component inventories; block publication if privacy and completeness cannot both be verified.

## 3. Versioned release and notices

- [x] 3.1 Add release automation triggered by version tags using a documented version format, and publish version and source-revision tags only after required tests and privacy checks pass; verify pull-request runs cannot publish.
- [ ] 3.2 Publish only the already-inspected image index and verified metadata, including the final normalized SBOM, to public GHCR using narrowly scoped release permissions; verify published tags resolve to the inspected index digest and all intended artifacts are preserved.
- [x] 3.3 Add and verify the MIT license notices and document release/tag conventions, required checks, immutable-digest deployment, and rollback; ensure project-generated metadata omits personal author/contact details and local paths while the SBOM retains necessary component, license, checksum, and provenance data.

## 4. End-to-end verification

- [ ] 4.1 Rehearse the full build, SBOM normalization, inspection, and release flow in a non-public test mode or staging registry; verify synthetic personal contact fields are removed from the SBOM, forbidden project-generated values block release, the normalized SBOM remains complete and valid, and the accepted index and metadata remain unchanged end to end.
- [ ] 4.2 Update BUILD-01 through BUILD-07 roadmap checkboxes only after their acceptance criteria are verified, retaining stable IDs and safe evidence; verify no private configuration is added to public docs, source, or image inputs.
