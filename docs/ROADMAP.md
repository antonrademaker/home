# Home energy dashboard roadmap

Status: implementation in progress. The synthetic application and dashboard are implemented; provider coverage and broader platform validation remain open.

A reusable, read-only Home Assistant dashboard built with ASP.NET Core and Blazor, distributed as a container image. Household configuration is supplied privately at runtime. This document contains generic milestones only; local infrastructure inventory and deployment decisions belong outside version control.

## Tracking progress

Check off a task only after its acceptance criteria are verified. Add a commit or test reference as evidence. Keep household-specific results, identifiers, credentials, and open deployment questions out of this file. IDs shared with a private implementation plan refer to the same task and must retain the same meaning.

## Application and data

- [x] **APP-01 — Establish the .NET solution.** ASP.NET Core backend API and Blazor frontend, with reusable Razor components and platform abstractions suitable for a possible future MAUI Blazor Hybrid client. Choose render mode and supported runtime versions. Evidence: Release solution build and local `/` plus `/api/dashboard` smoke checks.
- [x] **APP-03 — Provide synthetic mode.** Run from a fresh clone without credentials or network access to a household. Cover normal operation, negative prices, missing forecasts, charging, and upstream outages. Evidence: `SyntheticEnergyDataSourceTests` and synthetic-mode endpoint smoke check.
- [x] **DATA-03 — Define runtime entity mapping.** Map semantic roles to configurable Home Assistant entity IDs. Publish schemas and placeholder examples, never actual household mappings. Evidence: `EnergyRuntimeConfigurationTests`.
- [x] **DATA-09 — Normalize data.** Define measurements, forecasts, and price intervals with explicit units, UTC timestamps, availability, pricing basis, and source/freshness metadata. Keep supplier and display timezone configurable. Evidence: `NormalizedContractTests` and `PriceChartSelectionTests`.
- [x] **APP-04 — Build a responsive overview.** Show current/upcoming electricity prices, forecast/actual solar production, grid import/export, and EV status. Present unavailable and stale readings clearly. Evidence: `DashboardComponentTests` and 375px headless-browser viewport check.
- [x] **APP-05 — Chart upcoming prices.** Preserve provider interval boundaries, missing intervals, negative prices, and daylight-saving transitions. Label the price axis, distinguish negative and percentile price bands, and reveal an interval's time and price when selected. Evidence: `PriceChartSelectionTests` and `DashboardComponentTests`.
- [ ] **APP-06 — Integrate Home Assistant.** Keep credentials server-side. Implement validated reads, timeouts, bounded retries, and data-returning forecast actions where needed; expose no device-control routes.
- [x] **APP-07 — Handle partial failures.** Cache last-known data with explicit age and availability; avoid requiring a database for the first release. Evidence: `DashboardCacheTests`, `EnergyPollingServiceTests`, and `DashboardComponentTests`.
- [x] **APP-08 — Add health checks and safe logs.** Separate process health from upstream availability. Redact credentials and unrelated provider payloads. Evidence: `/health/live`, `/health/sources`, and `HomeAssistantEntityClientTests`.
- [x] **APP-09 — Test meaningful behavior.** Cover units, tariff intervals, daylight-saving boundaries, unavailable versus zero, stale data, and credential exclusion from browser assets/responses. Evidence: 45 passing Release tests.
- [ ] **APP-10 — Verify mobile usability.** Test Safari, narrow screens, touch interactions, chart readability, and error/loading states. Include two-column price summaries, compact chart margins/bars, current-hour solar scrolling, and line-only history for the last 15 solar/net-power measurements; physical Safari validation remains required.
- [ ] **APP-13 — Extend current readings and touch details.** Label the latest-reading overview; make solar/grid/price cards expandable on touch and keyboard, distinguish grid import/export, and reuse price colours without implying household consumption or export earnings. Add privately mapped vehicle range/climate activity, a 24-hour battery graph, outside temperature/rain trends, and read-only cooling advice. Keep failures isolated, synthetic mode working. Verify tests and desktop/mobile preview before completion.
- [ ] **APP-12 — Support iOS Home Screen and offline disconnection.** Provide app-matching icons, an installable web app, a privacy-preserving disconnected page, and connection recovery. Verify synthetic browser coverage and Home Screen installation and offline recovery on a physical iOS device before completion.
- [ ] **DATA-12 — Preserve solar forecast baselines in Home Assistant.** Capture immutable day-ahead hourly forecasts with explicit target intervals and capture timestamps using a configurable local schedule. Compare with recorded production energy, normalizing units and handling resets, missing observations, and daylight-saving transitions. Verify Recorder inclusion, retention, backup coverage, and snapshot recovery without silently changing unrelated history policy. Keep baseline and latest forecasts distinct; never reconstruct missed forecasts from later revisions.
- [x] **APP-11 — Chart hourly solar forecasts and accuracy.** Show hourly forecast energy with completed-hour actuals, optional temperature/condition/cloud information, and inspectable intervals. Read fixed historical forecast baselines and measured production from Home Assistant to report forecast error and systematic bias separately from the latest forecast. Keep missing data distinct from zero and partial hours distinct from completed hours. Provide synthetic fixtures and focused tests, including units, source failures, local-day boundaries, and missing baseline history; add no device-control routes or application database. Verified with 70 passing Release tests, a published synthetic preview, desktop/mobile browser checks, and keyboard hour selection. Operational baseline capture/recovery remains tracked separately in DATA-12.

Acceptance: a responsive read-only dashboard runs with synthetic fixtures and supports externally configured real data, with passing behavior tests.

## Container image and release

- [x] **BUILD-01 — Package the application.** Use a multi-stage Dockerfile, Linux amd64 image, non-root runtime, targeted COPY operations, and only required runtime dependencies. Evidence: offline build and isolated non-root runtime rehearsal.
- [x] **BUILD-02 — Complete build-input and configuration boundaries.** Replace the initial deny-all `.dockerignore` with a reviewed source/build-input allowlist. Keep `.private/`, documentation, Git history, credentials, exports, and local artifacts excluded. Supply non-secret household settings through private runtime configuration and credentials through Secrets. Verify the same image accepts different synthetic household configurations without rebuilding. Evidence: `test_review_build_inputs.py`, runtime configuration guidance, and two isolated synthetic configurations using the same image.
- [x] **BUILD-03 — Exercise the image.** Verify startup validation, synthetic mode, health endpoints, graceful shutdown, and restart behavior. Evidence: isolated lifecycle checks on the offline image.
- [x] **BUILD-04 — Add CI validation.** Build and run tests on pull requests without household credentials or home-network connectivity. Evidence: [successful PR validation](https://github.com/antonrademaker/home/actions/runs/47433926364) and [failed privacy validation](https://github.com/antonrademaker/home/actions/runs/47419870708).
- [x] **BUILD-07 — Enforce the image privacy gate.** Inspect every shipped image layer, configuration/history/labels, frontend bundle, and attached provenance/SBOM metadata. Scope the project's privacy claim to information introduced by this project; do not attribute information already present in third-party or base-image layers to this project. Scan project-built layers and project-generated configuration/metadata for secrets and personal configuration; review the explicit input allowlist. Prove detection using synthetic forbidden-value fixtures, never real personal values in CI. Limit project-generated metadata to deliberately public project/revision identifiers, except that the SBOM may also include component identity, versions/package URLs, checksums, license data/notices, and provenance needed for a complete, valid inventory. Omit personal author/contact details and local machine paths from the SBOM, preserve required license notices, and verify the normalized SBOM remains schema-valid and component-complete. Block publication if privacy and completeness cannot both be verified, avoid printing sensitive matches, and publish only the inspected digest. Never copy a secret into a layer built by this project; deleting it in a later layer does not remove it from an image. Evidence: the [`v0.1.0` release run](https://github.com/antonrademaker/home/actions/runs/47501657297) passed the gate before publication, synthetic gate tests, and an independent anonymous check that the published tags resolve to the inspected index with all 17 referenced artifacts intact.
- [x] **BUILD-05 — Publish versioned images.** Push public GHCR release/commit tags after privacy checks pass. Deploy immutable digests; initially keep cluster deployment manual. Evidence: `v0.1.0` and its full source-revision tag were published by the [release run](https://github.com/antonrademaker/home/actions/runs/47501657297), resolve anonymously to the inspected index digest, and are documented for [digest-based deployment](../README.md#versioned-releases).
- [x] **BUILD-06 — Add license and release documentation.** Apply the MIT license with correct attribution and document release conventions and required checks. Evidence: [MIT license](../LICENSE), an offline image check of the exact notice, and [release guidance](../README.md#versioned-releases).

Acceptance: CI publishes a traceable, inspected image containing generic code and synthetic defaults only. Runtime configuration changes require no image rebuild.

## Kubernetes deployment

- [x] **K8S-04 — Document Talos bootstrap.** Supply sanitized examples for a single-node cluster, compatible version selection, workload scheduling on the control plane, network plugin, and health verification. Generated machine secrets and actual addresses stay private. Evidence: `infra/talos/README.md`, strict synthetic Talos configuration validation, and verified single-node bootstrap.
- [x] **K8S-05 — Document administration.** Use `talosctl` and `kubectl`; protect administrative credentials and restrict management endpoints to the intended network. Evidence: private credential ACLs, explicit contexts, unauthenticated API rejection, and IPv6 probe. See `infra/talos/README.md`.
- [x] **K8S-06 — Establish ingress.** Select a maintained ingress controller and document explicit private-address exposure; do not assume a LoadBalancer Service automatically receives an address. Evidence: pinned MetalLB layer-2 and Traefik configuration under `infra/talos`, synthetic ingress response, and excluded-source probe.
- [x] **K8S-08 — Provide application manifests.** Namespace, ConfigMap schema/example, Secret references, Deployment, ClusterIP Service, and Ingress with placeholders. Include probes and appropriate container security settings.
- [ ] **K8S-09 — Measure resource budgets.** Set requests/limits from application measurements while preserving node/control-plane capacity.
- [ ] **K8S-10 — Document lifecycle exercises.** Deployment, inspection, pod recovery, rollout, rollback, and Talos diagnostics without SSH.
- [ ] **K8S-11 — Design unattended maintenance.** Make schedule/timezone configurable; separate Talos image updates, Kubernetes upgrades, and application releases. Require supported upgrade paths, backups, recovery tests, health checks, notification, and explicit handling of single-node downtime.
- [ ] **TLS-05 — Configure cert-manager.** Provide DNS-01 issuer examples and private credential references; verify staging issuance before production.
- [ ] **TLS-10 — Verify the access boundary.** Confirm intended local access and blocked public access across applicable IPv4/IPv6 paths. Do not include real addresses or hostnames in public test evidence.

Acceptance: a reproducible deployment supports trusted HTTPS and the intended private network boundary, without credentials or personal configuration in published manifests.

## Operations

- [ ] **OPS-03 — Verify rollout and rollback.** Exercise version changes and document compatibility requirements.
- [ ] **OPS-04 — Test backup and recovery.** Protect etcd snapshots, machine secrets, and runtime configuration in encrypted off-node storage. Test restoration and separately recoverable keys.
- [ ] **OPS-05 — Observe sustained operation.** Check resource usage, restart count, image storage, and logs over representative operation.
- [ ] **OPS-06 — Write the runbook.** Cover setup, upgrades, rotation, certificate renewal, backup/restore, troubleshooting, and expected command outcomes.
- [ ] **OPS-09 — Configure notifications.** Support private alert configuration, deduplication, and recovery messages. Document shared failure boundaries and unavailable notification channels.
- [ ] **OPS-08 — Review release contents.** Inspect intended public source/history, fixtures, logs, images, and CI output for personal information before publication.

Acceptance: release is reproducible and recoverable, with documented maintenance and tested failure handling.

## Open implementation choices

- Blazor render mode, supported .NET version, and UI/chart dependencies.
- Supported Talos/Kubernetes versions and ingress exposure approach.
- Runtime configuration schema and provider-specific forecast/price adapters.
- Maintenance scheduler, update cadence, reboot policy, backup retention, and alert routing.
- DNS-provider automation support and certificate challenge delegation where needed.

Resolve these with technical evidence and record generic outcomes here. Keep deployment-specific answers in private configuration and notes.
