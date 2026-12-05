from contextlib import redirect_stderr, redirect_stdout
import copy
import hashlib
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts" / "privacy"))
sys.path.insert(0, str(ROOT / "tests"))
import betterleaks_scan
import normalize_oci as oci
import privacy_gate
import verify_scan
from normalize_spdx import NormalizationError
from test_inspect_oci import LAYER_TYPE, layer
from test_normalize_oci import create_candidate, read_output
from test_normalize_spdx import FixtureValidator, fixture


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

    def run_cli(self, scan, *, schema_error=None):
        arguments = {
            "source": self.source,
            "schema": self.schema,
            "dockerfile": self.repo / "Dockerfile",
            "base-manifest": self.base_manifest,
            "base-config": self.base_config,
            "repo-root": self.repo,
            "output": self.output,
            "evidence": self.evidence,
        }
        argv = ["privacy_gate.py"]
        for name, value in arguments.items():
            argv.extend(("--" + name, str(value)))
        stdout, stderr = io.StringIO(), io.StringIO()
        with patch.object(privacy_gate, "PRIVACY", self.privacy), patch.object(
            privacy_gate, "load_schema", return_value=FixtureValidator(), side_effect=schema_error
        ), patch.object(
            verify_scan, "scan_and_verify", side_effect=scan
        ), patch.object(sys, "argv", argv), redirect_stdout(stdout), redirect_stderr(stderr):
            status = privacy_gate.main()
        return status, stdout.getvalue(), stderr.getvalue()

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

    @unittest.skipUnless(
        os.environ.get("SPDX_SCHEMA_PATH") and os.environ.get("BETTERLEAKS_TEST_IMAGE"),
        "SPDX schema and scanner image are required",
    )
    def test_complete_gate_normalizes_sbom_and_blocks_project_layer_leaks(self):
        self.assertEqual(betterleaks_scan.IMAGE, os.environ["BETTERLEAKS_TEST_IMAGE"])
        schema = Path(os.environ["SPDX_SCHEMA_PATH"])
        runtime = os.environ.get("BETTERLEAKS_TEST_RUNTIME", "docker")
        base_layer, base_diff = layer({"base.txt": "synthetic"})
        base_config = {"rootfs": {"type": "layers", "diff_ids": [base_diff]},
                       "history": [{"created_by": "base"}]}
        config_raw = oci.encode(base_config)
        manifest_raw = oci.encode({
            "schemaVersion": 2,
            "config": {"digest": "sha256:" + sha256(config_raw), "size": len(config_raw)},
            "layers": [{}],
        })
        self.base_config.write_bytes(config_raw)
        self.base_manifest.write_bytes(manifest_raw)
        (self.repo / "Dockerfile").write_bytes(
            b"FROM synthetic@sha256:" + sha256(manifest_raw).encode("ascii")
            + b" AS runtime\nCOPY src/app.cs /app/\n"
        )

        sbom = fixture()
        sbom["packages"][0]["downloadLocation"] = "https://example.invalid/component.tar.gz"
        sbom["packages"][0]["sourceInfo"] = "/home/synthetic/source"
        sbom["files"] = [{
            "SPDXID": "SPDXRef-File",
            "fileName": "usr/share/example/file",
            "checksums": [{"algorithm": "SHA256", "checksumValue": "b" * 64}],
            "fileContributors": ["Person: Example Author"],
        }]

        def candidate(path, content, *, deleted=False):
            project_layer, project_diff = layer({"app/example.txt": content})
            layers = [(base_layer, LAYER_TYPE), (project_layer, LAYER_TYPE)]
            diffs = [base_diff, project_diff]
            history = [*base_config["history"], {"created_by": "project"}]
            if deleted:
                deletion, deletion_diff = layer({"app/.wh.example.txt": ""})
                layers.append((deletion, LAYER_TYPE))
                diffs.append(deletion_diff)
                history.append({"created_by": "delete"})
            config = {"rootfs": {"type": "layers", "diff_ids": diffs}, "history": history}
            return create_candidate(path, image_config=config, image_layers=layers, sbom=sbom)

        original_image, original_attachments = candidate(self.source, "synthetic")
        with patch.object(privacy_gate, "PRIVACY", self.privacy):
            evidence = privacy_gate.run_gate(
                self.source, schema, self.repo / "Dockerfile", self.base_manifest,
                self.base_config, self.repo, self.output, self.evidence, runtime,
            )
            image, _, attachments, _ = read_output(self.output)
            normalized = attachments[oci.SPDX][1]["predicate"]
            self.assertTrue(privacy_gate.load_schema(schema).is_valid(normalized))
            self.assertEqual(original_image, image)
            self.assertEqual(original_attachments[1]["digest"], attachments[oci.PROVENANCE][0]["digest"])
            expected_sbom = copy.deepcopy(sbom)
            del expected_sbom["packages"][0]["supplier"]
            del expected_sbom["packages"][0]["sourceInfo"]
            expected_sbom["packages"][0]["originator"] = "Organization: Example Project"
            expected_sbom["creationInfo"]["creators"] = ["Tool: Synthetic Scanner"]
            del expected_sbom["files"][0]["fileContributors"]
            self.assertEqual(expected_sbom, normalized)
            self.assertEqual("sha256:" + sha256(self.output.read_bytes()), evidence["candidate_archive_digest"])
            self.assertEqual(
                (evidence["index_digest"], evidence["sbom_digest"], evidence["artifact_digests"]),
                verify_scan.candidate_artifacts(self.output),
            )

            token = "ghp_" + sha256(b"synthetic scanner test")[:36]
            for name, value, deleted, reason in (
                ("deleted-canary", "SYNTHETIC_FORBIDDEN_12345", True, "Synthetic forbidden value detected"),
                ("scanner-finding", token, False, "Unapproved scanner finding"),
            ):
                with self.subTest(case=name):
                    source = self.root / (name + "-source.tar")
                    output = self.root / (name + "-output.tar")
                    evidence_path = self.root / (name + "-evidence.json")
                    candidate(source, value, deleted=deleted)
                    with self.assertRaisesRegex(NormalizationError, reason) as error:
                        privacy_gate.run_gate(
                            source, schema, self.repo / "Dockerfile", self.base_manifest,
                            self.base_config, self.repo, output, evidence_path, runtime,
                        )
                    self.assertNotIn(value, str(error.exception))
                    self.assertFalse(output.exists())
                    self.assertFalse(evidence_path.exists())

    def test_cli_reports_the_failed_stage_and_safe_scanner_category(self):
        def fail(*_args):
            raise NormalizationError("Unapproved scanner finding")

        status, stdout, stderr = self.run_cli(fail)

        self.assertEqual(1, status)
        self.assertIn("Checking reviewed build inputs", stdout)
        self.assertIn("Normalizing OCI candidate", stdout)
        self.assertIn("Inspecting image", stdout)
        self.assertNotIn("Verifying and recording the candidate", stdout)
        self.assertIn("unapproved scanner finding", stderr)
        self.assertIn("publication is blocked", stderr)
        self.assertNotIn(str(self.root), stdout + stderr)
        self.assertFalse(self.output.exists())
        self.assertFalse(self.evidence.exists())

    def test_cli_reports_private_sbom_metadata_without_disclosing_it(self):
        private_value = "synthetic-person@example.invalid"
        sbom = fixture()
        sbom["packages"][0]["comment"] = private_value
        create_candidate(self.source, sbom=sbom)

        status, stdout, stderr = self.run_cli(self.synthetic_scan_result)

        self.assertEqual(1, status)
        self.assertIn("SBOM contains unhandled private metadata", stderr)
        self.assertIn("publication is blocked", stderr)
        self.assertNotIn(private_value, stdout + stderr)
        self.assertNotIn(str(self.root), stdout + stderr)
        self.assertFalse(self.output.exists())
        self.assertFalse(self.evidence.exists())

    def test_cli_reports_successful_stages_without_exposing_paths(self):
        status, stdout, stderr = self.run_cli(self.synthetic_scan_result)

        self.assertEqual(0, status)
        self.assertIn("Verifying and recording the candidate", stdout)
        self.assertIn("Privacy checks completed", stdout)
        self.assertEqual("", stderr)
        self.assertNotIn(str(self.root), stdout)
        self.assertTrue(self.output.exists())
        self.assertTrue(self.evidence.exists())

    def test_cli_explains_unsupported_oci_artifact_format(self):
        create_candidate(self.source, attestation_artifact_type=None)

        status, stdout, stderr = self.run_cli(self.synthetic_scan_result)

        self.assertEqual(1, status)
        self.assertIn("Normalizing OCI candidate", stdout)
        self.assertNotIn("Inspecting image", stdout)
        self.assertIn("unsupported OCI attestation artifact", stderr)
        self.assertIn("publication is blocked", stderr)
        self.assertFalse(self.output.exists())
        self.assertFalse(self.evidence.exists())

    def test_cli_does_not_disclose_unknown_errors_or_extra_arguments(self):
        sensitive = "SYNTHETIC_PRIVATE_VALUE_9182 " + str(self.root)
        errors = (
            NormalizationError(sensitive),
            NormalizationError("Unapproved scanner finding", sensitive),
            AttributeError(sensitive),
            IndexError(sensitive),
            OverflowError(sensitive),
            RecursionError(sensitive),
        )
        for error in errors:
            with self.subTest(error_type=type(error).__name__, argument_count=len(error.args)):
                def fail(*_args):
                    raise error

                status, stdout, stderr = self.run_cli(fail)
                self.assertEqual(1, status)
                self.assertIn("unclassified failure", stderr)
                self.assertIn("publication is blocked", stderr)
                self.assertNotIn(sensitive, stdout + stderr)
                self.assertNotIn(str(self.root), stdout + stderr)
                self.assertFalse(self.output.exists())
                self.assertFalse(self.evidence.exists())

    def test_cli_sanitizes_schema_io_failures(self):
        sensitive = "SYNTHETIC_PRIVATE_VALUE_9182 " + str(self.root)

        status, stdout, stderr = self.run_cli(
            self.synthetic_scan_result, schema_error=OSError(sensitive)
        )

        self.assertEqual(1, status)
        self.assertIn("SPDX schema is unavailable", stderr)
        self.assertIn("publication is blocked", stderr)
        self.assertNotIn(sensitive, stdout + stderr)
        self.assertNotIn(str(self.root), stdout + stderr)
        self.assertFalse(self.output.exists())
        self.assertFalse(self.evidence.exists())

    def test_cli_sanitizes_malformed_image_configuration(self):
        private_value = "SYNTHETIC_PRIVATE_VALUE_9182"
        create_candidate(self.source, image_config={"rootfs": private_value, "history": []})
        scan_and_verify = verify_scan.scan_and_verify

        def inspect(*args):
            with patch.object(
                verify_scan.inspect_oci, "trusted_base",
                return_value=({"layers": []}, {"rootfs": {"diff_ids": []}, "history": []}),
            ):
                return scan_and_verify(*args)

        status, stdout, stderr = self.run_cli(inspect)

        self.assertEqual(1, status)
        self.assertIn("Inspecting image", stdout)
        self.assertIn("unclassified failure", stderr)
        self.assertNotIn(private_value, stdout + stderr)
        self.assertNotIn(str(self.root), stdout + stderr)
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
