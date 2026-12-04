"""Identify explicitly reviewed scanner matches in a verified SPDX statement."""

import hashlib
import re

from normalize_oci import SPDX, decode
from normalize_spdx import NormalizationError


HASH = re.compile(r"[0-9a-f]{64}\Z")
FIELDS = {"rule", "rule_hash", "reference_sha256", "match_fingerprint"}


def decoded_cpe_lines(statement):
    lines = {}
    line = 1

    def visit(value, path):
        nonlocal line
        if isinstance(value, dict):
            for key, item in value.items():
                if "\n" in key or "\r" in key:
                    raise NormalizationError("Unsupported SBOM metadata key")
                visit(item, (*path, key))
        elif isinstance(value, list):
            for index, item in enumerate(value):
                visit(item, (*path, index))
        else:
            text = "" if value is None else str(value)
            if (len(path) == 6 and path[:2] == ("predicate", "packages")
                    and isinstance(path[2], int) and path[3] == "externalRefs"
                    and isinstance(path[4], int) and path[5] == "referenceLocator"
                    and isinstance(value, str) and "\n" not in value and "\r" not in value):
                reference = statement["predicate"]["packages"][path[2]]["externalRefs"][path[4]]
                if (reference.get("referenceCategory") == "SECURITY"
                        and reference.get("referenceType") == "cpe23Type"
                        and value.startswith("cpe:2.3:")):
                    lines[line] = hashlib.sha256(value.encode("utf-8")).hexdigest()
            line += text.count("\n") + 1

    visit(statement, ())
    return lines


def approved_indexes(report, statement_raw, sbom_digest, baseline):
    """Return only exact reviewed indexes, not a complete scan or gate result."""
    if (not isinstance(baseline, dict) or set(baseline) != {"scanner_version", "approved"}
            or not isinstance(baseline["scanner_version"], str) or not baseline["scanner_version"]
            or not isinstance(baseline["approved"], list)):
        raise NormalizationError("Invalid reviewed findings baseline")
    approved = set()
    for entry in baseline["approved"]:
        if (not isinstance(entry, dict) or set(entry) != FIELDS
                or entry["rule"] != "generic-password"
                or any(not isinstance(entry[key], str) or not HASH.fullmatch(entry[key])
                       for key in FIELDS - {"rule"})):
            raise NormalizationError("Invalid reviewed findings baseline")
        key = tuple(entry[field] for field in ("rule", "rule_hash", "reference_sha256", "match_fingerprint"))
        if key in approved:
            raise NormalizationError("Duplicate reviewed finding")
        approved.add(key)

    if (not isinstance(report, dict) or report.get("schema_version") != "1"
            or not isinstance(report.get("scan"), dict)
            or report["scan"].get("state") != "complete"
            or report["scan"].get("betterleaks_version") != baseline["scanner_version"]
            or not isinstance(report.get("findings"), list)
            or type(report["scan"].get("num_findings")) is not int
            or report["scan"].get("num_findings") != len(report["findings"])):
        raise NormalizationError("Scanner report is incomplete or incompatible")
    if (not isinstance(sbom_digest, str) or not sbom_digest.startswith("sha256:")
            or not HASH.fullmatch(sbom_digest[7:])
            or "sha256:" + hashlib.sha256(statement_raw).hexdigest() != sbom_digest):
        raise NormalizationError("SBOM digest mismatch")
    statement = decode(statement_raw)
    if not isinstance(statement, dict) or statement.get("predicateType") != SPDX:
        raise NormalizationError("Unsupported SBOM statement")
    lines = decoded_cpe_lines(statement)
    result = set()
    for index, finding in enumerate(report["findings"]):
        if not isinstance(finding, dict):
            continue
        attributes, location, match = (finding.get(key) for key in ("attributes", "location", "match"))
        if not all(isinstance(item, dict) for item in (attributes, location, match)):
            continue
        number = location.get("start_line")
        if (attributes.get("resource") != "container.artifact"
                or attributes.get("container.layer_digest") != sbom_digest
                or attributes.get("container.representation") != "decoded"
                or location.get("path") != "@artifact/" + sbom_digest + "#decoded"
                or type(number) is not int or type(location.get("end_line")) is not int
                or location["end_line"] != number
                or number not in lines):
            continue
        key = (finding.get("rule_id"), finding.get("rule_hash"), lines[number], match.get("fingerprint"))
        if all(isinstance(item, str) for item in key) and key in approved:
            result.add(index)
    return frozenset(result)
