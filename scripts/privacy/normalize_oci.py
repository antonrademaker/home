"""Rebuild a BuildKit OCI index with a normalized SPDX attestation."""

import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import sys
import tarfile
import tempfile

from jsonschema.exceptions import SchemaError, ValidationError

from normalize_spdx import NormalizationError, image_source_paths, load_schema, normalize, unique_object


INDEX = "application/vnd.oci.image.index.v1+json"
MANIFEST = "application/vnd.oci.image.manifest.v1+json"
IMAGE_CONFIG = "application/vnd.oci.image.config.v1+json"
EMPTY_CONFIG = "application/vnd.oci.empty.v1+json"
ATTESTATION = "application/vnd.in-toto+json"
SPDX = "https://spdx.dev/Document"
PROVENANCE = "https://slsa.dev/provenance/v1"
STATEMENT_V1 = "https://in-toto.io/Statement/v1"
STATEMENT_V01 = "https://in-toto.io/Statement/v0.1"
MAX_JSON_SIZE = 128 * 1024 * 1024
DIGEST = re.compile(r"sha256:[0-9a-f]{64}\Z")


def decode(raw):
    return json.loads(raw, object_pairs_hook=unique_object)


def encode(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":")).encode("utf-8")


def verified_layer_files(candidate, layers, paths):
    found = set()
    for descriptor in layers:
        candidate.read_blob(descriptor)
        stream = candidate.archive.extractfile(candidate.blobs[descriptor["digest"]])
        if stream is None:
            raise NormalizationError("Image layer is missing")
        with stream, tempfile.SpooledTemporaryFile(max_size=8 * 1024 * 1024) as verified:
            hasher = hashlib.sha256()
            size = 0
            while chunk := stream.read(1024 * 1024):
                hasher.update(chunk)
                size += len(chunk)
                verified.write(chunk)
            if size != descriptor["size"] or "sha256:" + hasher.hexdigest() != descriptor["digest"]:
                raise NormalizationError("Image layer changed during provenance verification")
            verified.seek(0)
            with tarfile.open(fileobj=verified, mode="r|*") as archive:
                for item in archive:
                    raw_name = item.name.removeprefix("./")
                    name = "/" + raw_name
                    if item.isfile() and not raw_name.startswith("/") and name in paths:
                        found.add(name)
    return frozenset(found)


class Candidate:
    def __init__(self, archive):
        self.archive = archive
        self.entries = {}
        self.blobs = {}
        for member in archive:
            if member.isdir():
                continue
            if not member.isfile() or member.name in self.entries:
                raise NormalizationError("Invalid OCI archive entries")
            self.entries[member.name] = member

    def read_entry(self, name, max_size=MAX_JSON_SIZE):
        member = self.entries.get(name)
        if member is None or member.size > max_size:
            raise NormalizationError("Missing or oversized OCI metadata")
        stream = self.archive.extractfile(member)
        if stream is None:
            raise NormalizationError("Missing OCI content")
        return stream.read()

    def read_blob(self, descriptor, metadata=False):
        if not isinstance(descriptor, dict):
            raise NormalizationError("Invalid OCI descriptor")
        digest, size = descriptor.get("digest"), descriptor.get("size")
        if not isinstance(digest, str) or not DIGEST.fullmatch(digest) or type(size) is not int or size < 0:
            raise NormalizationError("Invalid OCI descriptor")
        name = "blobs/sha256/" + digest[7:]
        member = self.entries.get(name)
        if member is None or member.size != size:
            raise NormalizationError("Missing or invalid OCI blob")
        if metadata and size > MAX_JSON_SIZE:
            raise NormalizationError("Oversized OCI metadata")
        stream = self.archive.extractfile(member)
        if stream is None:
            raise NormalizationError("Missing OCI content")
        hasher = hashlib.sha256()
        parts = [] if metadata else None
        while chunk := stream.read(1024 * 1024):
            hasher.update(chunk)
            if parts is not None:
                parts.append(chunk)
        if hasher.hexdigest() != digest[7:]:
            raise NormalizationError("OCI blob digest mismatch")
        self.blobs[digest] = member
        return b"".join(parts) if parts is not None else None

    def read_json(self, descriptor, media_type):
        if not isinstance(descriptor, dict) or descriptor.get("mediaType") != media_type:
            raise NormalizationError("Unexpected OCI media type")
        value = decode(self.read_blob(descriptor, metadata=True))
        if not isinstance(value, dict):
            raise NormalizationError("Invalid OCI metadata")
        return value

    def replace(self, descriptor, raw, new_blobs):
        digest = "sha256:" + hashlib.sha256(raw).hexdigest()
        new_blobs[digest] = raw
        return {**descriptor, "digest": digest, "size": len(raw)}


def prepare(candidate, validator):
    layout = decode(candidate.read_entry("oci-layout"))
    if layout != {"imageLayoutVersion": "1.0.0"}:
        raise NormalizationError("Unsupported OCI layout")
    root = decode(candidate.read_entry("index.json"))
    if not isinstance(root, dict):
        raise NormalizationError("Invalid OCI index")
    manifests = root.get("manifests")
    if root.get("schemaVersion") != 2 or not isinstance(manifests, list) or len(manifests) != 1:
        raise NormalizationError("Expected one OCI index")
    index = candidate.read_json(manifests[0], INDEX)
    entries = index.get("manifests")
    if index.get("schemaVersion") != 2 or not isinstance(entries, list) or len(entries) != 2:
        raise NormalizationError("Expected one image and one attestation manifest")
    if not all(isinstance(entry, dict) for entry in entries):
        raise NormalizationError("Invalid OCI descriptors")
    images = [entry for entry in entries if entry.get("platform") == {"architecture": "amd64", "os": "linux"}]
    attestations = [entry for entry in entries if entry.get("platform") == {"architecture": "unknown", "os": "unknown"}]
    if len(images) != 1 or len(attestations) != 1:
        raise NormalizationError("Unsupported OCI platforms")
    image, attestation = images[0], attestations[0]
    annotations = attestation.get("annotations", {})
    if (not isinstance(annotations, dict)
            or annotations.get("vnd.docker.reference.type") != "attestation-manifest"
            or annotations.get("vnd.docker.reference.digest") != image["digest"]):
        raise NormalizationError("Attestation image binding is invalid")

    image_manifest = candidate.read_json(image, MANIFEST)
    if image_manifest.get("schemaVersion") != 2 or image_manifest.get("mediaType") != MANIFEST:
        raise NormalizationError("Invalid image manifest")
    config = image_manifest.get("config", {})
    candidate.read_json(config, IMAGE_CONFIG)
    layers = image_manifest.get("layers")
    if not isinstance(layers, list) or not layers:
        raise NormalizationError("Image layers are missing")
    for layer in layers:
        if not isinstance(layer, dict) or layer.get("mediaType") not in (
            "application/vnd.oci.image.layer.v1.tar",
            "application/vnd.oci.image.layer.v1.tar+gzip",
        ):
            raise NormalizationError("Unsupported image layer")
        candidate.read_blob(layer)

    attestation_manifest = candidate.read_json(attestation, MANIFEST)
    expected_subject = {key: image[key] for key in ("mediaType", "digest", "size")}
    if (attestation_manifest.get("schemaVersion") != 2
            or attestation_manifest.get("mediaType") != MANIFEST
            or attestation_manifest.get("artifactType") != "application/vnd.docker.attestation.manifest.v1+json"
            or attestation_manifest.get("subject") != expected_subject):
        subject = attestation_manifest.get("subject")
        config = attestation_manifest.get("config")
        print(
            "[DEBUG-8e71] attestation"
            f" schema={attestation_manifest.get('schemaVersion') == 2}"
            f" media={attestation_manifest.get('mediaType') == MANIFEST}"
            f" artifact={attestation_manifest.get('artifactType') == 'application/vnd.docker.attestation.manifest.v1+json'}"
            f" subject_present={isinstance(subject, dict)}"
            f" subject_fields_match={isinstance(subject, dict) and all(subject.get(key) == value for key, value in expected_subject.items())}"
            f" subject_exact={subject == expected_subject}"
            f" empty_config={isinstance(config, dict) and config.get('mediaType') == EMPTY_CONFIG}",
            file=sys.stderr,
        )
        raise NormalizationError("Attestation manifest binding is invalid")
    if candidate.read_json(attestation_manifest.get("config", {}), EMPTY_CONFIG) != {}:
        raise NormalizationError("Invalid attestation configuration")
    attached = attestation_manifest.get("layers")
    if not isinstance(attached, list) or len(attached) != 2:
        raise NormalizationError("Expected SPDX and provenance attestations")

    seen = set()
    replacement = {}
    new_layers = []
    for descriptor in attached:
        statement = candidate.read_json(descriptor, ATTESTATION)
        kind = statement.get("predicateType")
        annotations = descriptor.get("annotations", {})
        statement_type = statement.get("_type")
        if (kind not in (SPDX, PROVENANCE) or kind in seen or not isinstance(annotations, dict)
                or not (statement_type == STATEMENT_V1 or (kind == SPDX and statement_type == STATEMENT_V01))
                or annotations.get("in-toto.io/predicate-type") != kind):
            print(
                "[DEBUG-8e71] statement"
                f" spdx={kind == SPDX}"
                f" provenance={kind == PROVENANCE}"
                f" duplicate={isinstance(kind, str) and kind in seen}"
                f" annotations={isinstance(annotations, dict)}"
                f" v1={statement.get('_type') == 'https://in-toto.io/Statement/v1'}"
                f" v01={statement.get('_type') == 'https://in-toto.io/Statement/v0.1'}"
                f" predicate_matches={isinstance(annotations, dict) and annotations.get('in-toto.io/predicate-type') == kind}",
                file=sys.stderr,
            )
            raise NormalizationError("Unexpected attestation")
        if statement.get("subject") != []:
            raise NormalizationError("Unsupported attestation subject")
        seen.add(kind)
        if kind == SPDX:
            predicate = statement.get("predicate")
            packages = predicate.get("packages", []) if isinstance(predicate, dict) else []
            wanted = set()
            if isinstance(packages, list):
                for package in packages:
                    source = package.get("sourceInfo") if isinstance(package, dict) else None
                    if isinstance(source, str):
                        paths = image_source_paths(source)
                        if paths is not None:
                            wanted.update(paths)
            verified = verified_layer_files(candidate, layers, wanted) if wanted else frozenset()
            statement["predicate"] = normalize(predicate, validator, verified_image_paths=verified)
            descriptor = candidate.replace(descriptor, encode(statement), replacement)
        new_layers.append(descriptor)
    if seen != {SPDX, PROVENANCE}:
        raise NormalizationError("Missing required attestation")

    attestation_manifest["layers"] = new_layers
    attestation = candidate.replace(attestation, encode(attestation_manifest), replacement)
    index["manifests"] = [image if item is images[0] else attestation for item in entries]
    root["manifests"] = [candidate.replace(manifests[0], encode(index), replacement)]
    return layout, root, replacement


def write_candidate(candidate, layout, root, replacements, output):
    # Changed source blobs must not accompany the normalized output.
    reachable = collect_reachable(candidate, root, replacements)
    if not reachable.issubset(set(candidate.blobs) | set(replacements)):
        raise NormalizationError("Missing OCI content")
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as file:
            temporary = Path(file.name)
            with tarfile.open(fileobj=file, mode="w") as archive:
                def add(name, data):
                    info = tarfile.TarInfo(name)
                    info.size = len(data)
                    archive.addfile(info, io.BytesIO(data))

                add("oci-layout", encode(layout))
                add("index.json", encode(root))
                for digest in sorted(reachable):
                    if digest in replacements:
                        add("blobs/sha256/" + digest[7:], replacements[digest])
                    else:
                        member = candidate.blobs[digest]
                        stream = candidate.archive.extractfile(member)
                        if stream is None:
                            raise NormalizationError("Missing OCI content")
                        hasher = hashlib.sha256()

                        class CheckedReader:
                            def read(self, size):
                                chunk = stream.read(size)
                                hasher.update(chunk)
                                return chunk

                        info = tarfile.TarInfo("blobs/sha256/" + digest[7:])
                        info.size = member.size
                        archive.addfile(info, CheckedReader())
                        if hasher.hexdigest() != digest[7:]:
                            raise NormalizationError("OCI blob changed during assembly")
            file.flush()
            os.fsync(file.fileno())
        os.link(temporary, output)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def collect_reachable(candidate, root, replacements):
    reachable = set()

    def walk(descriptor):
        digest = descriptor["digest"]
        if digest in reachable:
            return
        reachable.add(digest)
        media = descriptor.get("mediaType")
        if media not in (INDEX, MANIFEST):
            return
        raw = replacements.get(digest)
        if raw is None:
            raw = candidate.read_blob(descriptor, metadata=True)
        item = decode(raw)
        children = item.get("manifests", []) + item.get("layers", [])
        if "config" in item:
            children.append(item["config"])
        for child in children:
            walk(child)

    for descriptor in root["manifests"]:
        walk(descriptor)
    return reachable


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--schema", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        validator = load_schema(args.schema)
        with tarfile.open(args.source, "r:") as archive:
            candidate = Candidate(archive)
            layout, root, replacements = prepare(candidate, validator)
            write_candidate(candidate, layout, root, replacements, args.output)
    except NormalizationError as error:
        print(f"OCI normalization failed: {error}.", file=sys.stderr)
        return 1
    except (OSError, ValueError, KeyError, TypeError, tarfile.TarError, SchemaError, ValidationError):
        print("OCI normalization failed: invalid input or output unavailable.", file=sys.stderr)
        return 1
    print("OCI index assembled with a normalized SBOM; it has not passed the privacy gate.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
