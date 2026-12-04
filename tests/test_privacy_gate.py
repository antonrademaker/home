import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts" / "privacy"))
sys.path.insert(0, str(ROOT / "tests"))
import betterleaks_scan
import privacy_gate
import verify_scan
from normalize_spdx import NormalizationError
from test_normalize_oci import create_candidate
from test_normalize_spdx import FixtureValidator


def sha256(data):
    return hashlib.sha256(data).hexdigest()


class PrivacyGateTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.repo = self.root / "repo"
        self.repo.mkdir()
        (self.repo / "src").mkdir()
        (self.repo / "src" / "app.cs").write_text("synthetic", encoding="utf-8")
        dockerignore = b"**\n!src/\nsrc/**\n!src/app.cs\n"
        dockerfile = b"FROM synthetic@sha256:" + b"a" * 64 + b" AS runtime\nCOPY src/app.cs /app/\n"
        (self.repo / ".dockerignore").write_bytes(dockerignore)
        (self.repo / "Dockerfile").write_bytes(dockerfile)

        self.privacy = self.root / "privacy"
        self.privacy.mkdir()
        reviewed = {
            "dockerignore_sha256": sha256(dockerignore),
            "dockerfile_template_sha256": sha256(
                b"FROM synthetic@sha256:" + b"0" * 64 + b" AS runtime\nCOPY src/app.cs /app/\n"
            ),
        }
        self.reviewed = reviewed
        self.dockerfile = dockerfile
        (self.privacy / "reviewed_build_inputs.json").write_text(
            json.dumps(reviewed), encoding="utf-8"
        )
        (self.privacy / "forbidden_values.json").write_text(
            json.dumps(["SYNTHETIC_FORBIDDEN_12345"]), encoding="utf-8"
        )
        (self.privacy / "reviewed_sbom_findings.json").write_text(
            json.dumps({"scanner_version": betterleaks_scan.VERSION, "approved": []}),
            encoding="utf-8",
        )
        self.source = self.root / "source.oci.tar"
        create_candidate(self.source)
        self.schema = self.root / "schema.json"
        self.base_manifest = self.root / "base-manifest.json"
        self.base_config = self.root / "base-config.json"
        self.output = self.root / "normalized.oci.tar"
        self.evidence = self.root / "evidence.json"

    def run_gate(self):
        return privacy_gate.run_gate(
            self.source, self.schema, self.repo / "Dockerfile", self.base_manifest,
            self.base_config, self.repo, self.output, self.evidence, "podman",
        )

    def gate_patches(self, scan):
        return (
            patch.object(privacy_gate, "PRIVACY", self.privacy),
            patch.object(privacy_gate, "load_schema", return_value=FixtureValidator()),
            patch.object(verify_scan, "scan_and_verify", side_effect=scan),
        )

    def synthetic_scan_result(self, _source, candidate, *_args):
        candidate = Path(candidate)
        index_digest, sbom_digest, artifacts = verify_scan.candidate_artifacts(candidate)
        return {
            "candidate_sha256": sha256(candidate.read_bytes()),
            "index_digest": index_digest,
            "sbom_digest": sbom_digest,
            "artifact_digests": artifacts,
            "scanner_version": betterleaks_scan.VERSION,
            "scanner_findings": 0,
            "reviewed_sbom_findings": 0,
        }

    def test_publishes_only_digest_bound_normalized_candidate_and_safe_evidence(self):
        patches = self.gate_patches(self.synthetic_scan_result)
        with patches[0], patches[1], patches[2]:
            self.run_gate()

        evidence = json.loads(self.evidence.read_text(encoding="utf-8"))
        self.assertEqual("sha256:" + sha256(self.source.read_bytes()), evidence["source_digest"])
        self.assertEqual(
            "sha256:" + sha256(self.output.read_bytes()), evidence["candidate_archive_digest"]
        )
        self.assertEqual(
            verify_scan.candidate_artifacts(self.output)[0], evidence["index_digest"]
        )
        self.assertEqual(
            verify_scan.candidate_artifacts(self.output)[1], evidence["sbom_digest"]
        )
        self.assertEqual(
            verify_scan.candidate_artifacts(self.output)[2], evidence["artifact_digests"]
        )
        self.assertEqual(sha256(self.dockerfile), evidence["build_inputs"]["dockerfile_sha256"])
        self.assertEqual(
            self.reviewed["dockerfile_template_sha256"],
            evidence["build_inputs"]["dockerfile_template_sha256"],
        )
        self.assertNotIn(str(self.root), self.evidence.read_text(encoding="utf-8"))

    def test_scan_failure_leaves_no_candidate_or_evidence(self):
        def fail(*_args):
            raise NormalizationError("Synthetic forbidden value detected")

        patches = self.gate_patches(fail)
        with patches[0], patches[1], patches[2]:
            with self.assertRaisesRegex(NormalizationError, "Synthetic forbidden value detected"):
                self.run_gate()
        self.assertFalse(self.output.exists())
        self.assertFalse(self.evidence.exists())

    def test_passes_runtime_index_reference_to_scanner(self):
        reference = self.root / "runtime-index.json"
        patches = self.gate_patches(self.synthetic_scan_result)
        with patches[0], patches[1], patches[2] as scan:
            privacy_gate.run_gate(
                self.source, self.schema, self.repo / "Dockerfile", self.base_manifest,
                self.base_config, self.repo, self.output, self.evidence, "podman", reference,
            )
        self.assertEqual(reference, scan.call_args.args[-1])

    def test_build_boundary_drift_blocks_before_scanning(self):
        (self.repo / "Dockerfile").write_bytes(
            (self.repo / "Dockerfile").read_bytes() + b"# unreviewed\n"
        )
        patches = self.gate_patches(self.synthetic_scan_result)
        with patches[0], patches[1], patches[2] as scan:
            with self.assertRaisesRegex(NormalizationError, "requires review"):
                self.run_gate()
            scan.assert_not_called()
        self.assertFalse(self.output.exists())
        self.assertFalse(self.evidence.exists())

    def test_rejects_dockerfile_other_than_reviewed_boundary(self):
        other = self.root / "other-Dockerfile"
        other.write_bytes(self.dockerfile.replace(b"a" * 64, b"b" * 64))
        patches = self.gate_patches(self.synthetic_scan_result)
        with patches[0], patches[1], patches[2] as scan:
            with self.assertRaisesRegex(NormalizationError, "Dockerfile.*reviewed"):
                privacy_gate.run_gate(
                    self.source, self.schema, other, self.base_manifest, self.base_config,
                    self.repo, self.output, self.evidence, "podman",
                )
            scan.assert_not_called()
        self.assertFalse(self.output.exists())
        self.assertFalse(self.evidence.exists())

    def test_failed_candidate_link_removes_prepared_evidence(self):
        patches = self.gate_patches(self.synthetic_scan_result)
        original_link = privacy_gate.os.link
        calls = 0

        def fail_candidate_link(source, destination, *args, **kwargs):
            nonlocal calls
            calls += 1
            if calls == 2:
                raise OSError("synthetic link failure")
            return original_link(source, destination, *args, **kwargs)

        with patches[0], patches[1], patches[2], patch.object(
            privacy_gate.os, "link", side_effect=fail_candidate_link
        ):
            with self.assertRaisesRegex(NormalizationError, "output unavailable"):
                self.run_gate()
        self.assertFalse(self.output.exists())
        self.assertFalse(self.evidence.exists())


if __name__ == "__main__":
    unittest.main()
