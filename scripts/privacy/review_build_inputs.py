"""Verify that the image build boundary matches its reviewed version."""

import hashlib
import re

from normalize_spdx import NormalizationError


HASH = re.compile(r"[0-9a-f]{64}\Z")


def check(root, reviewed):
    if (not isinstance(reviewed, dict)
            or set(reviewed) != {"dockerignore_sha256", "dockerfile_sha256"}
            or any(not isinstance(value, str) or not HASH.fullmatch(value) for value in reviewed.values())):
        raise NormalizationError("Invalid reviewed build-input baseline")
    contents = {}
    for name, key in ((".dockerignore", "dockerignore_sha256"), ("Dockerfile", "dockerfile_sha256")):
        path = root / name
        try:
            if path.is_symlink() or not path.is_file():
                raise NormalizationError("Reviewed build boundary unavailable")
            data = path.read_bytes().replace(b"\r\n", b"\n")
        except OSError:
            raise NormalizationError("Reviewed build boundary unavailable") from None
        if hashlib.sha256(data).hexdigest() != reviewed[key]:
            raise NormalizationError("Image build boundary requires review")
        contents[name] = data
    try:
        lines = contents[".dockerignore"].decode("utf-8").splitlines()
    except UnicodeDecodeError:
        raise NormalizationError("Invalid build-input allowlist") from None
    for line in lines:
        if not line.startswith("!"):
            continue
        entry = line[1:]
        directory = entry.endswith("/")
        components = entry.rstrip("/").split("/")
        if (not entry or any(part in ("", ".", "..") or re.search(r"[*?\[\\]", part)
                             for part in components)):
            raise NormalizationError("Unsupported build-input allowlist")
        current = root
        for component in components:
            current = current / component
            if current.is_symlink():
                raise NormalizationError("Build input is a symbolic link")
        if not (current.is_dir() if directory else current.is_file()):
            raise NormalizationError("Reviewed build input unavailable")
