import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts" / "privacy"))
import extract_runtime_base
from normalize_spdx import NormalizationError


class ExtractRuntimeBaseTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.skopeo_dir = self.root / "skopeo"
        self.skopeo_dir.mkdir()
        self.config = json.dumps(
            {"rootfs": {"diff_ids": []}}, separators=(",", ":")
        ).encode()
        config_digest = "sha256:" + hashlib.sha256(self.config).hexdigest()
        manifest = {
            "schemaVersion": 2,
            "config": {"digest": config_digest, "size": len(self.config)},
            "layers": [],
        }
        self.manifest = json.dumps(manifest, separators=(",", ":")).encode()
        self.manifest_digest = "sha256:" + hashlib.sha256(self.manifest).hexdigest()
        self.dockerfile = self.root / "Dockerfile"
        self.dockerfile.write_text(
            f"FROM synthetic@{self.manifest_digest} AS runtime\n", encoding="utf-8"
        )
        (self.skopeo_dir / "manifest.json").write_bytes(self.manifest)
        (self.skopeo_dir / config_digest.removeprefix("sha256:")).write_bytes(self.config)
        self.manifest_output = self.root / "base-manifest.json"
        self.config_output = self.root / "base-config.json"

    def extract(self):
        extract_runtime_base.extract_runtime_base(
            self.skopeo_dir,
            self.dockerfile,
            self.manifest_output,
            self.config_output,
        )

    def test_extracts_flat_digest_named_blob_and_verifies_pinned_manifest(self):
        self.extract()

        self.assertEqual(self.manifest, self.manifest_output.read_bytes())
        self.assertEqual(self.config, self.config_output.read_bytes())

    def test_rejects_manifest_digest_mismatch_without_outputs(self):
        self.dockerfile.write_text(
            f"FROM synthetic@sha256:{'0' * 64} AS runtime\n", encoding="utf-8"
        )

        with self.assertRaises(NormalizationError):
            self.extract()

        self.assertFalse(self.manifest_output.exists())
        self.assertFalse(self.config_output.exists())

    def test_rejects_config_digest_mismatch_without_outputs(self):
        config_path = next(path for path in self.skopeo_dir.iterdir()
                           if path.name != "manifest.json")
        config_path.write_bytes(b'{"different":true}')

        with self.assertRaises(NormalizationError):
            self.extract()

        self.assertFalse(self.manifest_output.exists())
        self.assertFalse(self.config_output.exists())

    def test_refuses_to_overwrite_existing_outputs(self):
        self.manifest_output.write_bytes(b"existing")

        with self.assertRaises(NormalizationError):
            self.extract()

        self.assertEqual(b"existing", self.manifest_output.read_bytes())
        self.assertFalse(self.config_output.exists())


if __name__ == "__main__":
    unittest.main()
