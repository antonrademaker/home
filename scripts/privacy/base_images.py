"""Read pinned Dockerfile base images and normalize their version references."""

import argparse
from pathlib import Path
import re
import sys

from normalize_spdx import NormalizationError


FROM_LINE = re.compile(r"(?im)^[ \t]*from(?:[ \t]+|$)[^\r\n]*")
PINNED_STAGE = re.compile(
    r"(?P<prefix>[ \t]*(?i:FROM)[ \t]+)"
    r"(?P<repository>(?:[a-z0-9][a-z0-9._-]*:[0-9]+/)?"
    r"[a-z0-9][a-z0-9._-]*(?:/[a-z0-9][a-z0-9._-]*)*)"
    r"(?::(?P<tag>[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}))?"
    r"@(?P<digest>sha256:[0-9a-f]{64})"
    r"(?P<suffix>[ \t]+(?i:AS)[ \t]+(?P<stage>[A-Za-z0-9][A-Za-z0-9_-]*)[ \t]*)"
)


def stages(dockerfile):
    result = []
    for line in FROM_LINE.finditer(dockerfile):
        image = PINNED_STAGE.fullmatch(line.group())
        if image is None:
            raise NormalizationError("Unsupported or unpinned Dockerfile base image")
        result.append((line, image))
    if not result:
        raise NormalizationError("Dockerfile base image is missing")
    return result


def normalized_dockerfile(dockerfile):
    result = []
    position = 0
    for line, image in stages(dockerfile):
        result.append(dockerfile[position:line.start()])
        result.append(
            image["prefix"] + image["repository"]
            + (":reviewed" if image["tag"] else "")
            + "@sha256:" + "0" * 64 + image["suffix"]
        )
        position = line.end()
    result.append(dockerfile[position:])
    return "".join(result)


def runtime_base(dockerfile):
    matches = [image for _, image in stages(dockerfile) if image["stage"].lower() == "runtime"]
    if len(matches) != 1:
        raise NormalizationError("Dockerfile must have one pinned runtime base")
    return matches[0]["repository"], matches[0]["digest"]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dockerfile", type=Path, required=True)
    args = parser.parse_args()
    try:
        if args.dockerfile.is_symlink() or not args.dockerfile.is_file():
            raise NormalizationError("Dockerfile unavailable")
        repository, digest = runtime_base(args.dockerfile.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, NormalizationError):
        print("Runtime base reference unavailable or invalid.", file=sys.stderr)
        return 1
    print(f"docker://{repository}@{digest}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
