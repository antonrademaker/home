"""Attribute scanner findings after OCI inspection; this is not a release gate."""

from pathlib import Path
import re
import shutil
import sys
import tarfile
import tempfile
import zlib

import betterleaks_scan
import inspect_oci
from normalize_oci import Candidate, DIGEST, INDEX, MANIFEST, SPDX
from normalize_spdx import NormalizationError
from reviewed_sbom_findings import approved_indexes, decoded_cpe_lines


BASE_EXCEPTION = (
    "sha256:fe352e0958400a53c82d391ecbefabd1aaa605935272b43068dca6cfa178b161",
    "/usr/share/dotnet/shared/Microsoft.NETCore.App/11.0.0/System.Formats.Tar.dll",
)


def extract_base_exception(candidate, base_config, output):
    diff, path = BASE_EXCEPTION
    if not DIGEST.fullmatch(diff) or not re.fullmatch(r"/[A-Za-z0-9._/-]+", path):
        raise NormalizationError("Invalid scanner exception")
    diffs = base_config["rootfs"]["diff_ids"]
    if diff not in diffs:
        return False
    if diffs.count(diff) != 1 or "/../" in path or "/./" in path:
        raise NormalizationError("Invalid scanner exception")
    root = inspect_oci.decode(candidate.read_entry("index.json"))
    index = candidate.read_json(root["manifests"][0], INDEX)
    image = next(item for item in index["manifests"] if item["platform"]["os"] == "linux")
    manifest = candidate.read_json(image, MANIFEST)
    descriptor = manifest["layers"][diffs.index(diff)]
    candidate.read_blob(descriptor)
    stream = candidate.archive.extractfile(candidate.blobs[descriptor["digest"]])
    if stream is None:
        raise NormalizationError("Scanner exception file unavailable")
    matches = 0
    with stream, tarfile.open(fileobj=stream, mode="r|*") as archive:
        for item in archive:
            if "/" + item.name.removeprefix("./") != path:
                continue
            matches += 1
            if matches != 1 or not item.isfile() or item.size > 128 * 1024 * 1024:
                raise NormalizationError("Scanner exception file invalid")
            content = archive.extractfile(item)
            if content is None:
                raise NormalizationError("Scanner exception file unavailable")
            with content, output.open("wb") as target:
                shutil.copyfileobj(content, target)
    if matches != 1:
        raise NormalizationError("Scanner exception file unavailable")
    return True


def exception_config(config):
    diff, path = BASE_EXCEPTION
    prefilter = (
        'prefilter = \'\'\'attributes["resource"] == "container.file" && '
        f'attributes["container.diff_id"] == "{diff}" && attributes["path"] == "{path}"\'\'\''
    )
    if config.count("prefilter = 'false'") != 1:
        raise NormalizationError("Unsupported scanner configuration")
    return config.replace("prefilter = 'false'", prefilter, 1)


def scan_and_verify(source_path, candidate_path, validator, dockerfile, base_manifest_path,
                    base_config_path, scanner, baseline, forbidden_values, runtime,
                    base_reference_path=None):
    """Run and attribute a scan of one staged archive; this is not a release gate."""
    try:
        with tempfile.TemporaryDirectory(prefix="image-privacy-") as directory:
            staged = Path(directory) / "candidate.tar"
            shutil.copyfile(candidate_path, staged)
            digest = betterleaks_scan.file_digest(staged)
            extracted = Path(directory) / "base.bin"
            base_manifest, base_config = inspect_oci.trusted_base(
                dockerfile, base_manifest_path, base_config_path, base_reference_path
            )
            with tarfile.open(source_path, "r:") as source, tarfile.open(staged, "r:") as candidate:
                original, normalized = Candidate(source), Candidate(candidate)
                inspect_oci.inspect(original, normalized, validator, base_manifest, base_config, scanner)
                excepted = extract_base_exception(normalized, base_config, extracted)
            if excepted:
                betterleaks_scan.scan_file(extracted, runtime, forbidden_values=forbidden_values)
                config = exception_config(betterleaks_scan.scanner_config(runtime, forbidden_values))
                report = betterleaks_scan._scan_archive(staged, runtime, config)
            else:
                report = betterleaks_scan.scan_archive(staged, runtime, forbidden_values=forbidden_values)
            with tarfile.open(source_path, "r:") as source, tarfile.open(staged, "r:") as candidate:
                assessment = verify(
                    Candidate(source), Candidate(candidate), validator,
                    dockerfile, base_manifest_path, base_config_path, scanner, report, baseline,
                    base_reference_path,
                )
            if betterleaks_scan.file_digest(staged) != digest:
                raise NormalizationError("Candidate changed during inspection")
            index, sbom, artifacts = candidate_artifacts(staged)
            return {
                "candidate_sha256": digest.hex(),
                "index_digest": index,
                "sbom_digest": sbom,
                "scanner_version": betterleaks_scan.VERSION,
                "scanner_findings": len(report["findings"]),
                "reviewed_sbom_findings": assessment["reviewed_sbom_findings"],
                "artifact_digests": artifacts,
            }
    except (OSError, EOFError, tarfile.TarError, ValueError, KeyError, TypeError, zlib.error):
        raise NormalizationError("Scanner verification unavailable") from None


def candidate_artifacts(path):
    with tarfile.open(path, "r:") as archive:
        candidate = Candidate(archive)
        root = inspect_oci.decode(candidate.read_entry("index.json"))
        index_descriptor = root["manifests"][0]
        index = candidate.read_json(index_descriptor, INDEX)
        image = next(item for item in index["manifests"] if item["platform"]["os"] == "linux")
        attestation = next(item for item in index["manifests"] if item["platform"]["os"] == "unknown")
        image_manifest = candidate.read_json(image, MANIFEST)
        attestation_manifest = candidate.read_json(attestation, MANIFEST)
        sbom = next(item for item in attestation_manifest["layers"]
                    if item["annotations"]["in-toto.io/predicate-type"] == SPDX)
        descriptors = [
            index_descriptor, image, attestation, image_manifest["config"],
            attestation_manifest["config"], *image_manifest["layers"], *attestation_manifest["layers"],
        ]
        for descriptor in descriptors:
            candidate.read_blob(descriptor)
        return index_descriptor["digest"], sbom["digest"], sorted(
            {descriptor["digest"] for descriptor in descriptors}
        )


def verify(source, candidate, validator, dockerfile, base_manifest_path, base_config_path,
           scanner, report, baseline, base_reference_path=None):
    base_manifest, base_config = inspect_oci.trusted_base(
        dockerfile, base_manifest_path, base_config_path, base_reference_path
    )
    inspect_oci.inspect(source, candidate, validator, base_manifest, base_config, scanner)

    root = inspect_oci.decode(candidate.read_entry("index.json"))
    index_descriptor = root["manifests"][0]
    index = candidate.read_json(index_descriptor, INDEX)
    image = next(item for item in index["manifests"] if item["platform"]["os"] == "linux")
    attestation = next(item for item in index["manifests"] if item["platform"]["os"] == "unknown")
    manifest = candidate.read_json(image, MANIFEST)
    attestation_manifest = candidate.read_json(attestation, MANIFEST)
    sbom = next(item for item in attestation_manifest["layers"]
                if item["annotations"]["in-toto.io/predicate-type"] == SPDX)
    statement = candidate.read_blob(sbom, metadata=True)
    approved = approved_indexes(report, statement, sbom["digest"], baseline)
    base_diffs = base_config["rootfs"]["diff_ids"]

    for position, finding in enumerate(report["findings"]):
        attributes = finding.get("attributes") if isinstance(finding, dict) else None
        if not isinstance(attributes, dict) or attributes.get("container.index_digest") != index_descriptor["digest"]:
            raise NormalizationError("Scanner finding is not bound to the candidate index")
        if position in approved:
            if (attributes.get("container.digest") != attestation["digest"]
                    or attributes.get("container.config_digest") != attestation_manifest["config"]["digest"]):
                raise NormalizationError("Scanner finding is not bound to the candidate attestation")
            continue
        layer_index = attributes.get("container.layer_index")
        if (not isinstance(layer_index, str) or len(layer_index) > 10
                or not layer_index.isascii() or not layer_index.isdecimal()):
            raise NormalizationError("Unapproved scanner finding")
        number = int(layer_index)
        if (number >= len(base_diffs)
                or attributes.get("resource") != "container.file"
                or attributes.get("container.digest") != image["digest"]
                or attributes.get("container.config_digest") != manifest["config"]["digest"]
                or attributes.get("container.layer_digest") != manifest["layers"][number]["digest"]
                or attributes.get("container.diff_id") != base_diffs[number]
                or attributes.get("container.platform") != "linux/amd64"):
            location = finding.get("location", {})
            location = location if isinstance(location, dict) else {}
            line = location.get("start_line")
            cpe_lines = decoded_cpe_lines(inspect_oci.decode(statement))
            cpe = cpe_lines.get(line) if type(line) is int else None
            match = finding.get("match", {})
            match = match if isinstance(match, dict) else {}
            print(
                "[DEBUG-8e71] finding"
                f" in_base={number < len(base_diffs)}"
                f" file={attributes.get('resource') == 'container.file'}"
                f" artifact={attributes.get('resource') == 'container.artifact'}"
                f" image={attributes.get('container.digest') == image['digest']}"
                f" attestation={attributes.get('container.digest') == attestation['digest']}"
                f" sbom={attributes.get('container.layer_digest') == sbom['digest']}"
                f" decoded={attributes.get('container.representation') == 'decoded'}"
                f" cpe={cpe is not None}"
                f" generic={finding.get('rule_id') == 'generic-password'}"
                f" rule_known={any(item['rule_hash'] == finding.get('rule_hash') for item in baseline['approved'])}"
                f" reference_known={cpe is not None and any(item['reference_sha256'] == cpe for item in baseline['approved'])}"
                f" fingerprint_known={any(item['match_fingerprint'] == match.get('fingerprint') for item in baseline['approved'])}",
                file=sys.stderr,
            )
            raise NormalizationError("Unapproved scanner finding")
    return {"reviewed_sbom_findings": len(approved)}
