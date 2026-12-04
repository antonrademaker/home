#!/usr/bin/env bash
set -euo pipefail

runtime="${1:-docker}"
if [[ "$runtime" != "docker" && "$runtime" != "podman" ]]; then
  echo "Unsupported container runtime." >&2
  exit 1
fi
: "${RUNNER_TEMP:?RUNNER_TEMP is required}"
: "${SKOPEO_IMAGE:?SKOPEO_IMAGE is required}"

runtime_base=$(python scripts/privacy/base_images.py --dockerfile Dockerfile)
"$runtime" pull "$SKOPEO_IMAGE"
"$runtime" run --pull never --rm "$SKOPEO_IMAGE" inspect --raw "$runtime_base" \
  > "$RUNNER_TEMP/runtime-base-reference.json"
"$runtime" run --pull never --rm \
  --volume "$RUNNER_TEMP:/tmp/work" \
  "$SKOPEO_IMAGE" \
  --override-os linux --override-arch amd64 \
  copy --preserve-digests \
  "$runtime_base" \
  dir:/tmp/work/runtime-base
python scripts/privacy/extract_runtime_base.py \
  --skopeo-dir "$RUNNER_TEMP/runtime-base" \
  --dockerfile Dockerfile \
  --base-reference "$RUNNER_TEMP/runtime-base-reference.json" \
  --manifest-output "$RUNNER_TEMP/runtime-base-manifest.json" \
  --config-output "$RUNNER_TEMP/runtime-base-config.json"
python scripts/privacy/privacy_gate.py \
  --source "$RUNNER_TEMP/source.oci.tar" \
  --schema "$RUNNER_TEMP/spdx-schema.json" \
  --dockerfile Dockerfile \
  --base-reference "$RUNNER_TEMP/runtime-base-reference.json" \
  --base-manifest "$RUNNER_TEMP/runtime-base-manifest.json" \
  --base-config "$RUNNER_TEMP/runtime-base-config.json" \
  --repo-root . \
  --output "$RUNNER_TEMP/normalized-candidate.oci.tar" \
  --evidence "$RUNNER_TEMP/privacy-evidence.json" \
  --runtime "$runtime"
