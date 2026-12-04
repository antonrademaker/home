# Repository rules

## Public image and private runtime configuration

- Build a reusable application image with synthetic defaults. Supply all household-specific configuration at runtime: Home Assistant URL, entity IDs, supplier/account settings, tariff values, location, time zone, device identifiers, and deployment hostname/network addresses. Never bake real household values into code, frontend assets, fixtures, image layers, labels, or build arguments.
- Keep Home Assistant tokens, DNS credentials, certificates/private keys, Talos credentials, and kubeconfigs in private runtime/deployment storage. Use Kubernetes Secrets for credentials and private ConfigMaps or mounted configuration for non-secret household settings. Neither belongs in a public manifest. Generic configuration schemas and placeholder examples may be committed.
- Keep household plans and research in Git-ignored `.private/`. Exclude that directory, public docs, Git history, local files, backups, logs, and diagnostics from every image build stage. Public documentation must contain only generic project information and synthetic examples.
- Maintain an explicit `.dockerignore` allowlist as source files are introduced. Use targeted Dockerfile COPY operations. Include only reviewed application/build inputs; never widen the context to the entire repository for convenience.
- Build and test using synthetic data without access to the home network or household credentials. Keep a working mock mode; real-data mode must validate required runtime settings instead of falling back to hardcoded household values.
- Before publishing any image, implement and pass the BUILD-07 privacy gate in `docs/ROADMAP.md`. Inspect every shipped image layer, configuration/history/labels, and attached provenance/SBOM metadata. Scope the project's privacy claim to information introduced by this project; do not attribute information already present in third-party or base-image layers to this project. For project-generated metadata, allow deliberately public project/revision identifiers; for the SBOM, also retain component identity, versions/package URLs, checksums, license data/notices, and provenance needed for a complete, valid inventory. Omit personal author/contact details and local machine paths, and preserve required license notices. Block publication if the SBOM cannot meet both privacy and completeness requirements. Never copy a secret into a layer built by this project, even if it is deleted later.
- Treat secret scanning as one check, not proof that personal data is absent. Include synthetic forbidden-value tests and a review of the build-input allowlist. If a sensitive value is found, block publication, remove the source of the leak, rebuild, and rotate exposed credentials where applicable.
- Application logs and browser responses must exclude credentials and unrelated Home Assistant payloads. Runtime browser responses may contain the household readings required by the dashboard; they are not public build artifacts.

## Container build tooling

- For Podman and BuildKit interoperability, see [Using Podman with BuildKit](https://pythonspeed.com/articles/podman-buildkit/). The article is dated and demonstrates a privileged daemon; verify current compatibility and permissions before following it.

## Planning

Track public milestones in `docs/ROADMAP.md`. When working on the household deployment or its decisions, read `.private/PLAN.md` if available and keep household-specific progress and open questions there; never copy those details into public docs or commits. Contributors without private files can implement the public roadmap using synthetic data. Keep stable task IDs and leave implementation checkboxes open until verified. Use MIT licensing, public GHCR images, and versioned releases; apply the image privacy gate before publication and retain required license notices.
