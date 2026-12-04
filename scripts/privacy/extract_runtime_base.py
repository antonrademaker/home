"""Extract and verify the pinned runtime base metadata from a Skopeo dir transport."""

import argparse
import json
import os
from pathlib import Path
import re
import sys
import tempfile

import inspect_oci
from normalize_spdx import NormalizationError, unique_object


DIGEST = re.compile(r"sha256:[0-9a-f]{64}\Z")


def publish_pair(manifest_source, config_source, manifest_output, config_output):
    created = []
    try:
        os.link(manifest_source, manifest_output)
        created.append(manifest_output)
        os.link(config_source, config_output)
        created.append(config_output)
    except OSError:
        for path in created:
            try:
                path.unlink()
            except OSError:
                raise NormalizationError("Runtime base metadata cleanup failed") from None
        raise NormalizationError("Runtime base metadata output unavailable") from None


def extract_runtime_base(skopeo_dir, dockerfile, manifest_output, config_output, reference_path=None):
    skopeo_dir = Path(skopeo_dir)
    dockerfile = Path(dockerfile)
    manifest_output = Path(manifest_output)
    config_output = Path(config_output)
    reference_path = Path(reference_path) if reference_path is not None else None
    if (manifest_output.resolve() == config_output.resolve()
            or manifest_output.exists() or config_output.exists()):
        raise NormalizationError("Runtime base metadata output paths are invalid")

    manifest_source = skopeo_dir / "manifest.json"
    try:
        raw_manifest = manifest_source.read_bytes()
        manifest = json.loads(raw_manifest, object_pairs_hook=unique_object)
    except (OSError, ValueError, UnicodeDecodeError):
        raise NormalizationError("Runtime base manifest unavailable or invalid") from None
    if not isinstance(manifest, dict) or manifest.get("schemaVersion") != 2:
        raise NormalizationError("Runtime base manifest unavailable or invalid")
    descriptor = manifest.get("config")
    if (not isinstance(descriptor, dict)
            or not isinstance(descriptor.get("digest"), str)
            or not DIGEST.fullmatch(descriptor["digest"])
            or type(descriptor.get("size")) is not int
            or descriptor["size"] < 0):
        raise NormalizationError("Runtime base configuration descriptor invalid")

    config_source = skopeo_dir / descriptor["digest"][len("sha256:"):]
    try:
        if config_source.is_symlink() or not config_source.is_file():
            raise NormalizationError("Runtime base configuration unavailable")
        raw_config = config_source.read_bytes()
    except OSError:
        raise NormalizationError("Runtime base configuration unavailable") from None
    if len(raw_config) != descriptor["size"]:
        raise NormalizationError("Runtime base configuration digest mismatch")

    try:
        manifest_output.parent.mkdir(parents=True, exist_ok=True)
        config_output.parent.mkdir(parents=True, exist_ok=True)
        if (manifest_output.parent.stat().st_dev != config_output.parent.stat().st_dev
                or manifest_output.parent.stat().st_dev != skopeo_dir.stat().st_dev):
            raise NormalizationError("Runtime base metadata must share a filesystem")
        with tempfile.TemporaryDirectory(
            prefix="runtime-base-", dir=manifest_output.parent
        ) as directory:
            temporary = Path(directory)
            staged_manifest = temporary / "manifest.json"
            staged_config = temporary / "config.json"
            staged_manifest.write_bytes(raw_manifest)
            staged_config.write_bytes(raw_config)
            inspect_oci.trusted_base(dockerfile, staged_manifest, staged_config, reference_path)
            publish_pair(
                staged_manifest, staged_config, manifest_output, config_output
            )
    except NormalizationError:
        raise
    except (OSError, ValueError, TypeError):
        raise NormalizationError("Runtime base metadata verification failed") from None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--skopeo-dir", type=Path, required=True)
    parser.add_argument("--dockerfile", type=Path, required=True)
    parser.add_argument("--manifest-output", type=Path, required=True)
    parser.add_argument("--config-output", type=Path, required=True)
    parser.add_argument("--base-reference", type=Path)
    args = parser.parse_args()
    try:
        extract_runtime_base(
            args.skopeo_dir,
            args.dockerfile,
            args.manifest_output,
            args.config_output,
            args.base_reference,
        )
    except NormalizationError:
        print("Runtime base metadata verification failed.", file=sys.stderr)
        return 1
    print("Runtime base metadata verified against the Dockerfile.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
