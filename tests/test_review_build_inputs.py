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
        self.dockerfile = b"FROM synthetic\nCOPY src/ /src/\n"
        (self.root / ".dockerignore").write_bytes(self.ignore)
        (self.root / "Dockerfile").write_bytes(self.dockerfile)
        self.baseline = {
            "dockerignore_sha256": digest(self.ignore),
            "dockerfile_sha256": digest(self.dockerfile),
        }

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
