"""Normalize an SPDX 2.3 document before it is attached to an image."""

import argparse
import copy
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import posixpath
import re
import sys
import tempfile
from urllib.parse import urlsplit

from jsonschema import Draft7Validator
from jsonschema.exceptions import SchemaError, ValidationError


SCHEMA_SHA256 = "239208b7ac287b3cf5d9a9af23f9d69863971102a5e1587a27a398b43490b89b"
EMAIL = re.compile(r"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")
PERSON = re.compile(r"(?:^|[\s(])Person\s*:", re.IGNORECASE)
LOCAL_PATH = re.compile(
    r"(?:^|[\s\"'=])(?:[A-Za-z]:[\\/]|\\\\|file:/|"
    r"/(?:home|Users|root|tmp|var/tmp|private/tmp|workspace|workspaces|srv|mnt|media|run/user)(?:/|$))"
)
ORGANIZATION_EMAIL = re.compile(r"^(Organization:\s+.+?)\s*\([^()]*@[^()]*\)\s*$")
PATH_ONLY = re.compile(r"(?:[A-Za-z]:[\\/]|/|\\\\|file:/)[^\s]*\Z")
SOURCE_PATH = re.compile(r"(?:^|[\s\"'=])(?:[A-Za-z]:[\\/]|/(?!/)|\\\\|file:/)")
IMAGE_PATH = re.compile(r"/(?:usr|app|var/lib/dpkg)/[A-Za-z0-9._+@=~:/-]+\Z")


class NormalizationError(Exception):
    pass


def load_schema(path):
    data = path.read_bytes()
    if hashlib.sha256(data).hexdigest() != SCHEMA_SHA256:
        raise NormalizationError("Unrecognized SPDX schema")
    schema = json.loads(data)
    Draft7Validator.check_schema(schema)
    return Draft7Validator(schema)


def validate(document, validator):
    if not isinstance(document, dict):
        raise NormalizationError("Invalid SPDX document")
    if document.get("spdxVersion") != "SPDX-2.3":
        raise NormalizationError("Unsupported SPDX version")
    if not validator.is_valid(document):
        raise NormalizationError("SPDX schema validation failed")
    packages = document.get("packages")
    if not isinstance(packages, list) or not packages:
        raise NormalizationError("SPDX component inventory is missing")
    ids = [package["SPDXID"] for package in packages]
    if len(ids) != len(set(ids)):
        raise NormalizationError("SPDX component identifiers are not unique")


def normalize_actor(value):
    if PERSON.match(value.lstrip()):
        return None
    if EMAIL.search(value):
        match = ORGANIZATION_EMAIL.fullmatch(value)
        if not match:
            raise NormalizationError("Unrecognized contact field")
        return match.group(1)
    return value


def has_remote_download_location(package):
    location = package.get("downloadLocation")
    if not isinstance(location, str):
        return False
    if any(character.isspace() or ord(character) < 32 for character in location):
        raise NormalizationError("Invalid SBOM download location")
    try:
        parsed = urlsplit(location)
        _ = parsed.port
    except ValueError as error:
        raise NormalizationError("Invalid SBOM download location") from error
    hostname = parsed.hostname.lower().rstrip(".") if parsed.hostname else ""
    if (parsed.scheme not in ("http", "https") or not hostname
            or hostname == "localhost" or hostname.endswith((".localhost", ".local"))
            or parsed.username is not None or parsed.password is not None):
        return False
    try:
        address = ipaddress.ip_address(hostname)
    except ValueError:
        return True
    return address.is_global


def reject_remaining_private_values(value, *, context="SBOM", _debug_path=()):
    if isinstance(value, dict):
        for key, item in value.items():
            reject_remaining_private_values(key, context=context, _debug_path=(*_debug_path, "<key>"))
            safe_key = key if key in {
                "_type", "subject", "predicateType", "predicate", "buildDefinition", "buildType",
                "externalParameters", "internalParameters", "request", "configSource", "args",
                "frontend", "locals", "name", "builderPlatform", "buildConfig", "llbDefinition",
                "source", "infos", "filename", "data", "resolvedDependencies", "uri", "digest",
                "runDetails", "metadata", "buildkit_metadata", "invocationId", "packages",
                "creationInfo", "creators", "sourceInfo", "supplier", "originator",
            } else "<other>"
            reject_remaining_private_values(item, context=context, _debug_path=(*_debug_path, safe_key))
    elif isinstance(value, list):
        for item in value:
            reject_remaining_private_values(item, context=context, _debug_path=(*_debug_path, "[]"))
    elif isinstance(value, str):
        if PERSON.search(value) or EMAIL.search(value) or LOCAL_PATH.search(value):
            print(
                f"[DEBUG-8e71] metadata field={'.'.join(_debug_path)}"
                f" person={bool(PERSON.search(value))}"
                f" email={bool(EMAIL.search(value))}"
                f" local_path={bool(LOCAL_PATH.search(value))}",
                file=sys.stderr,
            )
            raise NormalizationError(f"{context} contains unhandled private metadata")


def image_source_paths(source):
    match = SOURCE_PATH.search(source)
    if match is None or not source[:match.start()].strip().endswith(":"):
        return None
    paths = source[match.end() - 1:].split(", ")
    if (not paths or any(not IMAGE_PATH.fullmatch(path) or posixpath.normpath(path) != path
                         for path in paths)):
        return None
    return frozenset(paths)


def normalize(document, validator, *, verified_image_paths=frozenset()):
    validate(document, validator)
    result = copy.deepcopy(document)
    removed_source_paths = set()
    for index, package in enumerate(result["packages"]):
        for key in ("supplier", "originator"):
            if key in package:
                actor = normalize_actor(package[key])
                if actor is None:
                    del package[key]
                else:
                    package[key] = actor
        source = package.get("sourceInfo")
        if isinstance(source, str) and SOURCE_PATH.search(source):
            if PATH_ONLY.fullmatch(source) and has_remote_download_location(package):
                del package["sourceInfo"]
                removed_source_paths.add(index)
            elif (paths := image_source_paths(source)) is not None and paths.issubset(verified_image_paths):
                pass
            else:
                raise NormalizationError("SBOM contains unhandled source path")
    creators = result["creationInfo"]["creators"]
    result["creationInfo"]["creators"] = [
        actor for creator in creators if (actor := normalize_actor(creator)) is not None
    ]
    for file in result.get("files", []):
        if "fileContributors" in file:
            retained = []
            for contributor in file["fileContributors"]:
                if PERSON.match(contributor.lstrip()):
                    continue
                if not contributor.startswith("Organization:"):
                    raise NormalizationError("SBOM contains unhandled contributor metadata")
                retained.append(normalize_actor(contributor))
            if retained:
                file["fileContributors"] = retained
            else:
                del file["fileContributors"]
    reject_remaining_private_values(result)
    validate(result, validator)
    for index, (before, after) in enumerate(zip(document["packages"], result["packages"], strict=True)):
        before_inventory = {k: v for k, v in before.items() if k not in ("supplier", "originator")}
        after_inventory = {k: v for k, v in after.items() if k not in ("supplier", "originator")}
        if index in removed_source_paths:
            del before_inventory["sourceInfo"]
        if before_inventory != after_inventory:
            raise NormalizationError("SPDX component inventory changed")
    for before, after in zip(document.get("files", []), result.get("files", []), strict=True):
        if ({k: v for k, v in before.items() if k != "fileContributors"}
                != {k: v for k, v in after.items() if k != "fileContributors"}):
            raise NormalizationError("SPDX file inventory changed")
    return result


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise NormalizationError("Duplicate JSON field")
        result[key] = value
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--schema", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        validator = load_schema(args.schema)
        document = json.loads(args.source.read_bytes(), object_pairs_hook=unique_object)
        normalized = normalize(document, validator)
        payload = (json.dumps(normalized, ensure_ascii=False, sort_keys=True, separators=(",", ":")) + "\n").encode("utf-8")
        temporary = None
        try:
            with tempfile.NamedTemporaryFile(dir=args.output.parent, delete=False) as output:
                temporary = Path(output.name)
                output.write(payload)
                output.flush()
                os.fsync(output.fileno())
            os.link(temporary, args.output)
        finally:
            if temporary is not None:
                temporary.unlink(missing_ok=True)
    except NormalizationError as error:
        print(f"SBOM normalization failed: {error}.", file=sys.stderr)
        return 1
    except (OSError, ValueError, SchemaError, ValidationError):
        print("SBOM normalization failed: invalid input or output unavailable.", file=sys.stderr)
        return 1
    print("SBOM normalization and schema validation succeeded.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
