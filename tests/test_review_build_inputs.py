import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts" / "privacy"))
import review_build_inputs as review


def digest(value):
    return hashlib.sha256(value.replace(b"\r\n", b"\n")).hexdigest()


class ReviewBuildInputsTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        (self.root / "src").mkdir()
        (self.root / "src" / "app.cs").write_text("synthetic", encoding="utf-8")
        self.ignore = b"**\n!src/\nsrc/**\n!src/app.cs\n"
        self.dockerfile = (
            b"FROM example.invalid/sdk:1.0@sha256:" + b"a" * 64 + b" AS build\n"
            b"FROM example.invalid/runtime:1.0@sha256:" + b"b" * 64 + b" AS runtime\n"
            b"COPY src/ /src/\n"
        )
        self.template = (
            b"FROM example.invalid/sdk:reviewed@sha256:" + b"0" * 64 + b" AS build\n"
            b"FROM example.invalid/runtime:reviewed@sha256:" + b"0" * 64 + b" AS runtime\n"
            b"COPY src/ /src/\n"
        )
        (self.root / ".dockerignore").write_bytes(self.ignore)
        (self.root / "Dockerfile").write_bytes(self.dockerfile)
        self.baseline = {
            "dockerignore_sha256": digest(self.ignore),
            "dockerfile_template_sha256": digest(self.template),
        }

    def test_allows_pinned_base_version_updates_and_records_actual_hashes(self):
        updated = self.dockerfile.replace(
            b":1.0@sha256:" + b"a" * 64, b":2.1@sha256:" + b"c" * 64
        ).replace(
            b":1.0@sha256:" + b"b" * 64, b":2.1@sha256:" + b"d" * 64
        )
        (self.root / "Dockerfile").write_bytes(updated)

        inputs = review.check(self.root, self.baseline)

        self.assertEqual(digest(updated), inputs["dockerfile_sha256"])
        self.assertEqual(digest(self.ignore), inputs["dockerignore_sha256"])
        self.assertEqual(digest(self.template), inputs["dockerfile_template_sha256"])

    def test_rejects_other_dockerfile_changes_and_unpinned_bases(self):
        changes = (
            self.dockerfile.replace(b"example.invalid/sdk", b"other.invalid/sdk"),
            self.dockerfile.replace(b" AS runtime", b" AS other"),
            self.dockerfile.replace(b"COPY src/ /src/", b"COPY . /src/"),
            self.dockerfile.replace(b"@sha256:" + b"b" * 64, b""),
            self.dockerfile.replace(b"@sha256:" + b"a" * 64, b"@sha256:1234"),
            self.dockerfile + b"RUN echo changed\n",
        )
        for changed in changes:
            with self.subTest(dockerfile=changed):
                (self.root / "Dockerfile").write_bytes(changed)
                with self.assertRaises(review.NormalizationError):
                    review.check(self.root, self.baseline)

    def test_requires_review_when_the_build_boundary_changes(self):
        review.check(self.root, self.baseline)
        for name in (".dockerignore", "Dockerfile"):
            path = self.root / name
            original = path.read_bytes()
            path.write_bytes(original + b"# changed\n")
            with self.subTest(name=name), self.assertRaises(review.NormalizationError):
                review.check(self.root, self.baseline)
            path.write_bytes(original)

    def test_allows_line_ending_conversion_but_not_unreviewed_wildcards(self):
        (self.root / "Dockerfile").write_bytes(self.dockerfile.replace(b"\n", b"\r\n"))
        review.check(self.root, self.baseline)
        contents = b"**\n!src/\n!src/**\n"
        (self.root / ".dockerignore").write_bytes(contents)
        self.baseline["dockerignore_sha256"] = digest(contents)
        with self.assertRaises(review.NormalizationError):
            review.check(self.root, self.baseline)

    def test_rejects_missing_build_inputs(self):
        path = self.root / "src" / "app.cs"
        path.unlink()
        with self.assertRaises(review.NormalizationError):
            review.check(self.root, self.baseline)

    def test_rejects_symlinked_build_inputs(self):
        path = self.root / "src" / "app.cs"
        path.unlink()
        try:
            path.symlink_to(self.root / "Dockerfile")
        except OSError:
            self.skipTest("Symbolic links unavailable")
        with self.assertRaises(review.NormalizationError):
            review.check(self.root, self.baseline)

    def test_committed_boundary_matches_reviewed_baseline(self):
        root = Path(__file__).resolve().parents[1]
        baseline = json.loads((root / "scripts" / "privacy" / "reviewed_build_inputs.json").read_bytes())
        review.check(root, baseline)


if __name__ == "__main__":
    unittest.main()
