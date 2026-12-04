"""Build a normalized OCI candidate and inspect it; publication is not implemented."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import tarfile
import tempfile
import zlib

from jsonschema.exceptions import SchemaError, ValidationError

import betterleaks_scan
import inspect_oci
import normalize_oci
from normalize_spdx import NormalizationError, load_schema, unique_object
import review_build_inputs
import verify_scan


ROOT = Path(__file__).resolve().parents[2]
PRIVACY = ROOT / "scripts" / "privacy"
SYNTHETIC_VALUE = re.compile(r"[A-Z0-9_]{8,128}\Z")

GATE_STAGES = {
    "inputs": "Checking reviewed build inputs and gate configuration",
    "normalize": "Normalizing OCI candidate and validating the SBOM",
    "inspect": "Inspecting image, metadata, and scanner findings",
    "record": "Verifying and recording the candidate and evidence",
}

SAFE_FAILURE_DETAILS = {
    "Image build boundary requires review": "the Dockerfile or build allowlist differs from the reviewed boundary",
    "Dockerfile does not match the reviewed build boundary": "the Dockerfile is outside the reviewed build boundary",
    "SPDX schema unavailable": "the SPDX schema is unavailable",
    "Unrecognized SPDX schema": "the SPDX schema does not match the pinned schema",
    "SPDX schema validation failed": "SPDX schema validation failed",
    "SPDX component inventory changed": "SBOM normalization changed the component inventory",
    "SPDX file inventory changed": "SBOM normalization changed the file inventory",
    "SBOM contains unhandled source path": "the SBOM contains an unhandled source path; investigate privately",
    "SBOM contains unhandled contributor metadata": "the SBOM contains unhandled contributor metadata; investigate privately",
    "SBOM contains unhandled private metadata": "the SBOM contains unhandled private metadata; investigate privately",
    "OCI metadata contains unhandled private metadata": "OCI metadata contains unhandled private metadata; investigate privately",
    "Synthetic forbidden value detected": "a synthetic forbidden-value check failed; investigate privately",
    "Invalid attestation manifest": "the OCI attestation manifest format is invalid",
    "Unsupported attestation artifact type": (
        "unsupported OCI attestation artifact format; check BuildKit OCI-artifact output settings"
    ),
    "Attestation image binding is invalid": "the OCI attestation descriptor does not bind to the image",
    "Attestation manifest binding is invalid": "the OCI attestation subject does not bind to the image",
    "Expected SPDX and provenance attestations": "the candidate must contain SPDX and provenance attestations",
    "Unsupported attestation predicate": "the attestation predicate is unsupported; SPDX and SLSA v1 are required",
    "Duplicate attestation predicate": "the candidate contains duplicate attestation predicates",
    "Invalid attestation annotations": "the attestation annotations are invalid",
    "Unsupported attestation statement type": "the in-toto statement version is unsupported; use v0.1 or v1",
    "Attestation predicate annotation mismatch": "the attestation predicate does not match its annotation",
    "Unsupported attestation subject": "the attestation statement subject is unsupported",
    "Unapproved scanner finding": "unapproved scanner finding; investigate privately before changing reviewed approvals",
    "Scanner report incomplete or incompatible": "the scanner report is incomplete or incompatible",
    "Scanner report is incomplete or incompatible": "the scanner report is incomplete or incompatible",
    "Scanner emitted unexpected diagnostics": "the scanner emitted unexpected diagnostics; investigate privately",
    "Scanner runtime unavailable": "the scanner container runtime is unavailable",
    "Scanner configuration unavailable": "the scanner configuration is unavailable",
    "Privacy gate candidate changed during inspection": "the candidate changed during inspection",
    "Candidate changed during inspection": "the candidate changed during inspection",
}


def read_json(path):
    try:
        return json.loads(path.read_bytes(), object_pairs_hook=unique_object)
    except (OSError, ValueError):
        raise NormalizationError("Privacy gate input unavailable or invalid") from None


def forbidden_values(path):
    values = read_json(path)
    if (not isinstance(values, list) or not values
            or any(not isinstance(value, str) or not SYNTHETIC_VALUE.fullmatch(value) for value in values)
            or len(values) != len(set(values))):
        raise NormalizationError("Invalid synthetic forbidden-value set")
    return values


def digest(path):
    value = hashlib.sha256()
    try:
        with path.open("rb") as stream:
            while chunk := stream.read(1024 * 1024):
                value.update(chunk)
    except OSError:
        raise NormalizationError("Privacy gate input unavailable") from None
    return "sha256:" + value.hexdigest()


def safe_publish(temporary, output, evidence_temporary, evidence):
    evidence_created = False
    try:
        os.link(evidence_temporary, evidence)
        evidence_created = True
        os.link(temporary, output)
    except OSError:
        if evidence_created:
            try:
                evidence.unlink(missing_ok=True)
            except OSError:
                raise NormalizationError("Privacy gate output cleanup failed") from None
        raise NormalizationError("Privacy gate output unavailable") from None


def run_gate(source, schema, dockerfile, base_manifest, base_config, repo_root,
             output, evidence, runtime, base_reference=None, *, report_progress=None):
    def progress(stage):
        if report_progress is not None:
            report_progress(stage)

    try:
        progress("inputs")
        source, output, evidence = (Path(path) for path in (source, output, evidence))
        dockerfile, repo_root = Path(dockerfile), Path(repo_root)
        if (output.resolve() == evidence.resolve() or source.resolve() in (output.resolve(), evidence.resolve())
                or output.exists() or evidence.exists()):
            raise NormalizationError("Privacy gate output paths are invalid")
        if dockerfile.resolve() != (repo_root / "Dockerfile").resolve():
            raise NormalizationError("Dockerfile does not match the reviewed build boundary")
        reviewed = read_json(PRIVACY / "reviewed_build_inputs.json")
        build_inputs = review_build_inputs.check(repo_root, reviewed)
        values = forbidden_values(PRIVACY / "forbidden_values.json")
        baseline = read_json(PRIVACY / "reviewed_sbom_findings.json")
        try:
            validator = load_schema(Path(schema))
        except OSError:
            raise NormalizationError("SPDX schema unavailable") from None

        progress("normalize")
        output.parent.mkdir(parents=True, exist_ok=True)
        evidence.parent.mkdir(parents=True, exist_ok=True)
        if output.parent.stat().st_dev != evidence.parent.stat().st_dev:
            raise NormalizationError("Privacy gate outputs must share a filesystem")
        with tempfile.TemporaryDirectory(prefix="image-privacy-", dir=output.parent) as directory:
            temporary = Path(directory) / "normalized.oci.tar"
            evidence_temporary = Path(directory) / "gate-evidence.json"
            source_digest = digest(source)
            with tarfile.open(source, "r:") as archive:
                candidate = normalize_oci.Candidate(archive)
                layout, index, replacements = normalize_oci.prepare(candidate, validator)
                normalize_oci.write_candidate(candidate, layout, index, replacements, temporary)
            progress("inspect")
            result = verify_scan.scan_and_verify(
                source, temporary, validator, dockerfile, Path(base_manifest),
                Path(base_config), inspect_oci.ForbiddenScanner(values), baseline,
                values, runtime, Path(base_reference) if base_reference is not None else None,
            )
            progress("record")
            candidate_digest = "sha256:" + result["candidate_sha256"]
            if digest(source) != source_digest or digest(temporary) != candidate_digest:
                raise NormalizationError("Privacy gate candidate changed during inspection")
            evidence_document = {
                "schema_version": 1,
                "source_digest": source_digest,
                "candidate_archive_digest": candidate_digest,
                "index_digest": result["index_digest"],
                "sbom_digest": result["sbom_digest"],
                "artifact_digests": result["artifact_digests"],
                "scanner_version": result["scanner_version"],
                "scanner_findings": result["scanner_findings"],
                "reviewed_sbom_findings": result["reviewed_sbom_findings"],
                "build_inputs": build_inputs,
            }
            evidence_temporary.write_text(
                json.dumps(evidence_document, sort_keys=True, separators=(",", ":")) + "\n",
                encoding="utf-8",
            )
            safe_publish(temporary, output, evidence_temporary, evidence)
    except NormalizationError:
        raise
    except (OSError, EOFError, ValueError, KeyError, TypeError, AttributeError,
            IndexError, OverflowError, RecursionError, tarfile.TarError,
            SchemaError, ValidationError, zlib.error):
        raise NormalizationError("Privacy gate failed or inspection was unavailable") from None
    return evidence_document


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for argument in (
        "source", "schema", "dockerfile", "base-manifest", "base-config",
        "repo-root", "output", "evidence",
    ):
        parser.add_argument("--" + argument, type=Path, required=True)
    parser.add_argument("--base-reference", type=Path)
    parser.add_argument("--runtime", choices=("docker", "podman"), default="docker")
    args = parser.parse_args()

    def report_progress(stage):
        print(f"Privacy gate: {GATE_STAGES[stage]}.", flush=True)

    try:
        run_gate(
            args.source, args.schema, args.dockerfile, args.base_manifest, args.base_config,
            args.repo_root, args.output, args.evidence, args.runtime, args.base_reference,
            report_progress=report_progress,
        )
    except NormalizationError as error:
        detail = None
        if len(error.args) == 1 and type(error.args[0]) is str:
            detail = SAFE_FAILURE_DETAILS.get(error.args[0])
        if detail is None:
            detail = "unclassified failure; investigate privately"
        print(f"Privacy gate failed ({detail}); publication is blocked.", file=sys.stderr)
        return 1
    print("Privacy checks completed for the recorded OCI index; this command does not publish.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
