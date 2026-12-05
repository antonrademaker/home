# GitHub Actions

This repository uses SHA-256 Git objects. Set `GIT_DEFAULT_HASH: sha256` in the
environment of every `actions/checkout` step so a newly initialized checkout
can fetch its commits.

For release and pull-request image validation, reuse the shared
[`gate_candidate.sh`](../../scripts/privacy/gate_candidate.sh) instead of
duplicating runtime-base references. It derives a digest-only reference from
the Dockerfile because Skopeo rejects tag-and-digest references. Keep
pull-request validation non-publishing.

Keep pull-request and release candidate build options aligned; BuildKit driver
defaults can emit incompatible attestation formats.

The publication job runs only on version tags, so CI does not exercise it.
Place Skopeo options after the subcommand: Skopeo 1.18 rejects global
`--authfile`. Use `copy --dest-authfile` for pushes, and `--no-creds` or
`--src-no-creds` for anonymous checks. Before tagging, rehearse publication
command changes against an isolated local registry.
