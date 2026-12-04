"""Run the experimental scanner safely; this is not a release gate."""

import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile

from normalize_spdx import NormalizationError, unique_object


IMAGE = (
    "ghcr.io/betterleaks/betterleaks@sha256:"
    "3ed325d48423f229c09338dc9ffc6ab6c2c5606d13bb1a67400aef44da3683e4"
)
VERSION = "2.0.0-rc.16"
TIMEOUT = 300


def file_digest(path):
    digest = hashlib.sha256()
    try:
        with open(path, "rb") as file:
            while chunk := file.read(1024 * 1024):
                digest.update(chunk)
    except OSError:
        raise NormalizationError("Scanner input unavailable") from None
    return digest.digest()


def run(runtime, *arguments):
    if runtime not in ("docker", "podman"):
        raise NormalizationError("Unsupported container runtime")
    try:
        return subprocess.run(
            [runtime, *map(str, arguments)], capture_output=True, check=False, timeout=TIMEOUT
        )
    except (OSError, subprocess.TimeoutExpired):
        raise NormalizationError("Scanner runtime unavailable") from None


def scanner_config(runtime, forbidden_values=()):
    result = run(runtime, "run", "--rm", "--network", "none", "--pull", "never", IMAGE, "config", "show")
    if result.returncode or result.stderr:
        raise NormalizationError("Scanner configuration unavailable")
    try:
        config, count = re.subn(
            r"(?ms)^prefilter = '''.*?'''", "prefilter = 'false'", result.stdout.decode("utf-8"), count=1
        )
    except UnicodeDecodeError:
        raise NormalizationError("Invalid scanner configuration") from None
    if count != 1:
        raise NormalizationError("Unsupported scanner configuration")
    for index, value in enumerate(forbidden_values):
        if not isinstance(value, str) or len(value) < 8:
            raise NormalizationError("Invalid synthetic forbidden value")
        config += (
            f'\n[[rules]]\nid = "project-forbidden-{index}"\n'
            'description = "Synthetic forbidden-value check"\n'
            f"regex = {json.dumps(value, ensure_ascii=True)}\n"
        )
    return config


def validate_result(result, raw, target, *, filesystem=False):
    try:
        report = json.loads(raw, object_pairs_hook=unique_object)
    except (ValueError, UnicodeDecodeError):
        raise NormalizationError("Invalid scanner report") from None
    if not isinstance(report, dict) or report.get("schema_version") != "1":
        raise NormalizationError("Invalid scanner report")
    scan, findings = report.get("scan"), report.get("findings")
    source = {"type": "filesystem", "targets": [target]} if filesystem else {
        "type": "container", "targets": ["archive:" + target]
    }
    if (not isinstance(scan, dict) or scan.get("state") != "complete"
            or scan.get("betterleaks_version") != VERSION
            or scan.get("source") != source
            or not isinstance(findings, list)
            or type(scan.get("num_findings")) is not int
            or scan["num_findings"] != len(findings)
            or not all(isinstance(finding, dict) for finding in findings)):
        raise NormalizationError("Scanner report incomplete or incompatible")
    count = len(findings)
    if result.returncode != (1 if count else 0) or result.stdout:
        raise NormalizationError("Scanner execution failed")
    if count:
        warning = rb"(?:[1-9]|1[0-2]):[0-5][0-9](?:AM|PM) WRN leaks found: " + str(count).encode() + rb"\r?\n"
        if not re.fullmatch(warning, result.stderr):
            raise NormalizationError("Scanner emitted unexpected diagnostics")
    elif result.stderr:
        raise NormalizationError("Scanner emitted unexpected diagnostics")
    return report


def scan_archive(path, runtime, *, forbidden_values=()):
    """Scan an archive; callers must separately bind and assess its findings."""
    return _scan_archive(path, runtime, scanner_config(runtime, forbidden_values))


def _scan_archive(path, runtime, config):
    return _scan(path, runtime, config, filesystem=False)


def scan_file(path, runtime, *, forbidden_values=()):
    """Scan separately extracted bytes without applying container exceptions."""
    return _scan(path, runtime, scanner_config(runtime, forbidden_values), filesystem=True)


def _scan(path, runtime, config, *, filesystem):
    with tempfile.TemporaryDirectory(prefix="image-privacy-") as directory:
        root = Path(directory)
        config_path, report_path = root / "scanner.toml", root / "report.json"
        config_path.write_text(config, encoding="utf-8")
        target = "/tmp/input.bin" if filesystem else "/tmp/input.tar"
        command = ("filesystem", target) if filesystem else ("container", "--archive", target)
        created = run(
            runtime, "create", "--network", "none", "--pull", "never", IMAGE, *command,
            "--config", "/tmp/scanner.toml", "--redact", "--silent",
            "--no-allow-signatures", "--validate=false", "--analyze=false", "--no-color",
            "--log-level", "warn", "--output", "/tmp/report.json",
        )
        if created.returncode or created.stderr:
            raise NormalizationError("Scanner container creation failed")
        try:
            container = created.stdout.decode("ascii").strip()
        except UnicodeDecodeError:
            raise NormalizationError("Invalid scanner container identifier") from None
        if not re.fullmatch(r"[0-9a-f]{12,64}", container):
            raise NormalizationError("Invalid scanner container identifier")
        try:
            archive_digest = file_digest(path)
            for source, destination in ((path, target), (config_path, "/tmp/scanner.toml")):
                expected = file_digest(source)
                copied = run(runtime, "cp", source, container + ":" + destination)
                if copied.returncode or copied.stderr:
                    raise NormalizationError("Scanner input staging failed")
                staged_copy = root / ("archive-copy.tar" if destination == target else "config-copy.toml")
                copied = run(runtime, "cp", container + ":" + destination, staged_copy)
                if (copied.returncode or copied.stderr or file_digest(staged_copy) != expected
                        or file_digest(source) != expected):
                    raise NormalizationError("Scanner input changed during staging")
            result = run(runtime, "start", "--attach", container)
            if file_digest(path) != archive_digest:
                raise NormalizationError("Scanner input changed during inspection")
            copied = run(runtime, "cp", container + ":/tmp/report.json", report_path)
            if copied.returncode or copied.stderr:
                raise NormalizationError("Scanner report unavailable")
            try:
                raw = report_path.read_bytes()
            except OSError:
                raise NormalizationError("Scanner report unavailable") from None
            return validate_result(result, raw, target, filesystem=filesystem)
        finally:
            removed = run(runtime, "rm", "-f", container)
            if removed.returncode or removed.stderr:
                raise NormalizationError("Scanner container cleanup failed")
