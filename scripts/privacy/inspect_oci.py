"""Inspect OCI content and synthetic forbidden values; this is not a release gate."""

import argparse
from collections import Counter
import gzip
import hashlib
import io
import json
from pathlib import Path
import sys
import tarfile
import zlib

from jsonschema.exceptions import SchemaError, ValidationError

import base_images
from normalize_oci import Candidate, INDEX, MANIFEST, decode, prepare
from normalize_spdx import NormalizationError, load_schema, reject_remaining_private_values, unique_object


def trusted_base(dockerfile, manifest_path, config_path, reference_path=None):
    _, digest = base_images.runtime_base(dockerfile.read_text(encoding="utf-8"))
    raw = manifest_path.read_bytes()
    reference = reference_path.read_bytes() if reference_path is not None else raw
    if "sha256:" + hashlib.sha256(reference).hexdigest() != digest:
        raise NormalizationError("Runtime base reference digest mismatch")
    selected_type = None
    if reference != raw:
        try:
            index = decode(reference)
        except (ValueError, UnicodeDecodeError):
            raise NormalizationError("Invalid runtime base index") from None
        if (not isinstance(index, dict) or index.get("schemaVersion") != 2
                or index.get("mediaType") not in (
                    "application/vnd.oci.image.index.v1+json",
                    "application/vnd.docker.distribution.manifest.list.v2+json",
                )
                or not isinstance(index.get("manifests"), list)):
            raise NormalizationError("Invalid runtime base index")
        manifest_digest = "sha256:" + hashlib.sha256(raw).hexdigest()
        matches = [
            item for item in index["manifests"]
            if isinstance(item, dict)
            and isinstance(item.get("platform"), dict)
            and item["platform"].get("os") == "linux"
            and item["platform"].get("architecture") == "amd64"
            and item.get("digest") == manifest_digest
            and type(item.get("size")) is int and item["size"] == len(raw)
            and item.get("mediaType") in (
                "application/vnd.oci.image.manifest.v1+json",
                "application/vnd.docker.distribution.manifest.v2+json",
            )
        ]
        if len(matches) != 1:
            raise NormalizationError("Runtime base index does not match the platform manifest")
        selected_type = matches[0]["mediaType"]
    manifest = decode(raw)
    if (not isinstance(manifest, dict) or manifest.get("schemaVersion") != 2
            or (selected_type is not None and "mediaType" in manifest
                and manifest["mediaType"] != selected_type)):
        raise NormalizationError("Invalid runtime base manifest")
    config_descriptor = manifest.get("config")
    if not isinstance(config_descriptor, dict):
        raise NormalizationError("Runtime base configuration is missing")
    config_raw = config_path.read_bytes()
    if (config_descriptor.get("digest") != "sha256:" + hashlib.sha256(config_raw).hexdigest()
            or config_descriptor.get("size") != len(config_raw)):
        raise NormalizationError("Runtime base configuration digest mismatch")
    config = decode(config_raw)
    if not isinstance(config, dict):
        raise NormalizationError("Invalid runtime base configuration")
    return manifest, config


def introduced(base, current):
    if isinstance(base, dict) and isinstance(current, dict):
        return {key: introduced(base[key], value) if key in base else value
                for key, value in current.items() if key not in base or base[key] != value}
    if isinstance(base, list) and isinstance(current, list):
        old = Counter(json.dumps(value, sort_keys=True, separators=(",", ":")) for value in base)
        additions = []
        for value in current:
            encoded = json.dumps(value, sort_keys=True, separators=(",", ":"))
            if old[encoded]:
                old[encoded] -= 1
            else:
                additions.append(value)
        return additions
    return current


class ForbiddenScanner:
    def __init__(self, values):
        if not isinstance(values, list) or not values:
            raise NormalizationError("Synthetic forbidden values are missing")
        if any(not isinstance(value, str) or len(value) < 8 for value in values):
            raise NormalizationError("Invalid synthetic forbidden value")
        self.patterns = [value.encode(encoding) for value in values
                         for encoding in ("utf-8", "utf-16-le", "utf-16-be")]
        self.overlap = max(map(len, self.patterns)) - 1

    def scan(self, chunks):
        tail = b""
        for chunk in chunks:
            data = tail + chunk
            if any(pattern in data for pattern in self.patterns):
                raise NormalizationError("Synthetic forbidden value detected")
            tail = data[-self.overlap:]

    def scan_json(self, value):
        reject_remaining_private_values(value, context="OCI metadata")
        self.scan([json.dumps(value, sort_keys=True, ensure_ascii=False).encode("utf-8")])


def read_stream(stream):
    while chunk := stream.read(1024 * 1024):
        yield chunk


def inspect(source, candidate, validator, base_manifest, base_config, scanner):
    _, expected, _ = prepare(source, validator)
    root = decode(candidate.read_entry("index.json"))
    if root != expected:
        raise NormalizationError("Candidate differs from the normalized source index")
    index = candidate.read_json(root["manifests"][0], INDEX)
    image = next(item for item in index["manifests"] if item["platform"]["os"] == "linux")
    attestation = next(item for item in index["manifests"] if item["platform"]["os"] == "unknown")
    image_manifest = candidate.read_json(image, MANIFEST)
    config = candidate.read_json(image_manifest["config"], "application/vnd.oci.image.config.v1+json")
    attestation_manifest = candidate.read_json(attestation, MANIFEST)
    for descriptor in attestation_manifest["layers"]:
        candidate.read_blob(descriptor, metadata=True)
    scanner.scan_json(root)
    scanner.scan_json(index)
    scanner.scan_json(image_manifest)
    scanner.scan_json(attestation_manifest)
    for descriptor in attestation_manifest["layers"]:
        payload = candidate.read_blob(descriptor, metadata=True)
        scanner.scan(read_stream(io.BytesIO(payload)))
        scanner.scan_json(decode(payload))

    layers = image_manifest["layers"]
    diffs = config.get("rootfs", {}).get("diff_ids")
    base_diffs = base_config.get("rootfs", {}).get("diff_ids")
    base_layers = base_manifest.get("layers")
    if (not isinstance(diffs, list) or not isinstance(base_diffs, list)
            or not isinstance(base_layers, list) or len(base_diffs) != len(base_layers)
            or len(diffs) != len(layers) or diffs[:len(base_diffs)] != base_diffs):
        raise NormalizationError("Runtime base layers do not match")
    base_history, history = base_config.get("history"), config.get("history")
    if (not isinstance(base_history, list) or not isinstance(history, list)
            or history[:len(base_history)] != base_history):
        raise NormalizationError("Runtime base history does not match")
    scanner.scan_json(introduced(base_config, config))

    for position, (layer, diff_id) in enumerate(zip(layers, diffs, strict=True)):
        candidate.read_blob(layer)
        member = candidate.blobs[layer["digest"]]
        stream = candidate.archive.extractfile(member)
        if stream is None:
            raise NormalizationError("Image layer is missing")
        decoded = gzip.GzipFile(fileobj=stream) if layer["mediaType"].endswith("+gzip") else stream
        hasher = hashlib.sha256()

        def contents():
            for chunk in read_stream(decoded):
                hasher.update(chunk)
                yield chunk

        if position < len(base_diffs):
            for _ in contents():
                pass
        else:
            scanner.scan(contents())
        if "sha256:" + hasher.hexdigest() != diff_id:
            raise NormalizationError("Uncompressed image layer digest mismatch")
        stream.close()

        stream = candidate.archive.extractfile(member)
        if stream is None:
            raise NormalizationError("Image layer is missing")
        with tarfile.open(fileobj=stream, mode="r|*") as archive:
            for item in archive:
                if item.isfile():
                    content = archive.extractfile(item)
                    if content is None:
                        raise NormalizationError("Image layer file is unavailable")
                    for _ in read_stream(content):
                        pass
        stream.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("source", "candidate", "schema", "dockerfile", "base-manifest", "base-config", "forbidden"):
        parser.add_argument("--" + option, type=Path, required=True)
    parser.add_argument("--base-reference", type=Path)
    args = parser.parse_args()
    try:
        validator = load_schema(args.schema)
        manifest, config = trusted_base(
            args.dockerfile, args.base_manifest, args.base_config, args.base_reference
        )
        values = json.loads(args.forbidden.read_bytes(), object_pairs_hook=unique_object)
        scanner = ForbiddenScanner(values)
        with tarfile.open(args.source, "r:") as original, tarfile.open(args.candidate, "r:") as normalized:
            inspect(Candidate(original), Candidate(normalized), validator, manifest, config, scanner)
    except NormalizationError as error:
        print(f"OCI inspection failed: {error}.", file=sys.stderr)
        return 1
    except (OSError, EOFError, ValueError, KeyError, TypeError, tarfile.TarError, zlib.error, SchemaError, ValidationError):
        print("OCI inspection failed: invalid input or inspection unavailable.", file=sys.stderr)
        return 1
    print("OCI content inspection completed; the release privacy gate is not yet implemented.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
