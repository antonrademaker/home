import hashlib
import os
import sys
import tarfile
import tempfile
from pathlib import Path
import unittest
import zlib
from unittest.mock import patch


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts" / "privacy"))
import inspect_oci
import betterleaks_scan
import normalize_oci as oci
import reviewed_sbom_findings
import verify_scan
from test_inspect_oci import LAYER_TYPE, layer
from test_normalize_oci import create_candidate
from test_normalize_spdx import FixtureValidator, fixture


class VerifyScanTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        root = Path(self.temporary.name)
        base_layer, base_diff = layer({"base.txt": "synthetic"})
        project_layer, project_diff = layer({"app/project.txt": "synthetic"})
        base_config = {
            "rootfs": {"type": "layers", "diff_ids": [base_diff]},
            "history": [{"created_by": "base"}],
        }
        config = {
            **base_config,
            "rootfs": {"type": "layers", "diff_ids": [base_diff, project_diff]},
            "history": [{"created_by": "base"}, {"created_by": "project"}],
        }
        self.base_layer = base_layer
        self.config = config
        raw_config = oci.encode(base_config)
        base_manifest = {
            "schemaVersion": 2,
            "config": {"digest": "sha256:" + hashlib.sha256(raw_config).hexdigest(), "size": len(raw_config)},
            "layers": [{}],
        }
        raw_manifest = oci.encode(base_manifest)
        self.dockerfile = root / "Dockerfile"
        self.dockerfile.write_text(
            "FROM synthetic@sha256:" + hashlib.sha256(raw_manifest).hexdigest() + " AS runtime\n",
            encoding="utf-8",
        )
        self.base_manifest, self.base_config = root / "manifest.json", root / "config.json"
        self.base_manifest.write_bytes(raw_manifest)
        self.base_config.write_bytes(raw_config)
        self.source, self.candidate = root / "source.tar", root / "candidate.tar"
        reference = "cpe:2.3:a:example:synthetic:1.0:*:*:*:*:*:*:*"
        sbom = fixture()
        sbom["packages"][0]["externalRefs"].append({
            "referenceCategory": "SECURITY",
            "referenceType": "cpe23Type",
            "referenceLocator": reference,
        })
        self.sbom = sbom
        create_candidate(self.source, image_config=config, sbom=sbom, image_layers=[
            (base_layer, LAYER_TYPE), (project_layer, LAYER_TYPE)
        ])
        self.validator = FixtureValidator()
        with tarfile.open(self.source, "r:") as archive:
            candidate = oci.Candidate(archive)
            layout, index, replacements = oci.prepare(candidate, self.validator)
            oci.write_candidate(candidate, layout, index, replacements, self.candidate)
        with tarfile.open(self.candidate, "r:") as archive:
            candidate = oci.Candidate(archive)
            root_index = oci.decode(candidate.read_entry("index.json"))
            index_descriptor = root_index["manifests"][0]
            index = candidate.read_json(index_descriptor, oci.INDEX)
            image = next(item for item in index["manifests"] if item["platform"]["os"] == "linux")
            attestation = next(item for item in index["manifests"] if item["platform"]["os"] == "unknown")
            manifest = candidate.read_json(image, oci.MANIFEST)
            attestation_manifest = candidate.read_json(attestation, oci.MANIFEST)
            sbom_descriptor = next(item for item in attestation_manifest["layers"]
                                   if item["annotations"]["in-toto.io/predicate-type"] == oci.SPDX)
            statement = candidate.read_blob(sbom_descriptor, metadata=True)
            line = next(iter(reviewed_sbom_findings.decoded_cpe_lines(oci.decode(statement))))
        self.finding = {"attributes": {
            "resource": "container.file",
            "container.index_digest": index_descriptor["digest"],
            "container.digest": image["digest"],
            "container.config_digest": manifest["config"]["digest"],
            "container.layer_index": "0",
            "container.layer_digest": manifest["layers"][0]["digest"],
            "container.diff_id": base_diff,
            "container.platform": "linux/amd64",
        }}
        self.report = {
            "schema_version": "1",
            "scan": {"state": "complete", "betterleaks_version": "synthetic", "num_findings": 1},
            "findings": [self.finding],
        }
        self.baseline = {"scanner_version": "synthetic", "approved": []}
        self.sbom_finding = {
            "rule_id": "generic-password",
            "rule_hash": "a" * 64,
            "match": {"fingerprint": "b" * 64},
            "attributes": {
                "resource": "container.artifact",
                "container.index_digest": index_descriptor["digest"],
                "container.digest": attestation["digest"],
                "container.config_digest": attestation_manifest["config"]["digest"],
                "container.layer_digest": sbom_descriptor["digest"],
                "container.representation": "decoded",
            },
            "location": {
                "path": "@artifact/" + sbom_descriptor["digest"] + "#decoded",
                "start_line": line,
                "end_line": line,
            },
        }
        self.approval = {
            "rule": "generic-password",
            "rule_hash": "a" * 64,
            "reference_sha256": hashlib.sha256(reference.encode()).hexdigest(),
            "match_fingerprint": "b" * 64,
        }

    def verify(self, reference=None):
        with tarfile.open(self.source, "r:") as source, tarfile.open(self.candidate, "r:") as candidate:
            verify_scan.verify(
                oci.Candidate(source), oci.Candidate(candidate), self.validator,
                self.dockerfile, self.base_manifest, self.base_config,
                inspect_oci.ForbiddenScanner(["SYNTHETIC_FORBIDDEN_12345"]), self.report, self.baseline,
                reference,
            )

    def test_attributes_base_findings_through_pinned_index(self):
        manifest = self.base_manifest.read_bytes()
        index = oci.encode({
            "schemaVersion": 2,
            "mediaType": oci.INDEX,
            "manifests": [{
                "mediaType": oci.MANIFEST,
                "digest": "sha256:" + hashlib.sha256(manifest).hexdigest(),
                "size": len(manifest),
                "platform": {"os": "linux", "architecture": "amd64"},
            }],
        })
        reference = self.base_manifest.with_name("reference.json")
        reference.write_bytes(index)
        self.dockerfile.write_text(
            "FROM synthetic@sha256:" + hashlib.sha256(index).hexdigest() + " AS runtime\n",
            encoding="utf-8",
        )

        with self.assertRaises(oci.NormalizationError):
            self.verify()
        self.verify(reference)
        self.report["scan"]["betterleaks_version"] = betterleaks_scan.VERSION
        self.baseline["scanner_version"] = betterleaks_scan.VERSION
        with patch.object(betterleaks_scan, "scan_archive", return_value=self.report):
            verify_scan.scan_and_verify(
                self.source, self.candidate, self.validator, self.dockerfile,
                self.base_manifest, self.base_config,
                inspect_oci.ForbiddenScanner(["SYNTHETIC_FORBIDDEN_12345"]), self.baseline,
                ["SYNTHETIC_FORBIDDEN_12345"], "podman", reference,
            )
        reference.write_bytes(index + b" ")
        with self.assertRaises(oci.NormalizationError):
            self.verify(reference)
        with patch.object(betterleaks_scan, "scan_archive") as scan:
            with self.assertRaises(oci.NormalizationError):
                verify_scan.scan_and_verify(
                    self.source, self.candidate, self.validator, self.dockerfile,
                    self.base_manifest, self.base_config,
                    inspect_oci.ForbiddenScanner(["SYNTHETIC_FORBIDDEN_12345"]), self.baseline,
                    ["SYNTHETIC_FORBIDDEN_12345"], "podman", reference,
                )
            scan.assert_not_called()

    def test_accepts_only_a_finding_bound_to_a_verified_base_layer(self):
        self.verify()
        for field, value in (
            ("resource", "container.artifact"),
            ("container.index_digest", "sha256:" + "0" * 64),
            ("container.digest", "sha256:" + "0" * 64),
            ("container.config_digest", "sha256:" + "0" * 64),
            ("container.layer_index", "1"),
            ("container.layer_index", "9" * 10000),
            ("container.layer_digest", "sha256:" + "0" * 64),
            ("container.diff_id", "sha256:" + "0" * 64),
        ):
            with self.subTest(field=field):
                original = self.finding["attributes"][field]
                self.finding["attributes"][field] = value
                with self.assertRaises(oci.NormalizationError):
                    self.verify()
                self.finding["attributes"][field] = original

    def test_rejects_untrusted_base(self):
        self.base_config.write_text("{}", encoding="utf-8")
        with self.assertRaises(oci.NormalizationError):
            self.verify()

    def test_exact_reviewed_sbom_finding_must_bind_to_attestation(self):
        self.report["findings"] = [self.sbom_finding]
        self.baseline["approved"] = [self.approval]
        self.verify()
        self.sbom_finding["attributes"]["container.digest"] = "sha256:" + "0" * 64
        with self.assertRaises(oci.NormalizationError):
            self.verify()

    def test_rejects_incomplete_scan_without_printing_findings(self):
        self.report["scan"]["state"] = "incomplete"
        self.report["findings"].append({"synthetic": "private-synthetic-value"})
        with self.assertRaises(oci.NormalizationError) as error:
            self.verify()
        self.assertNotIn("private-synthetic-value", str(error.exception))

    def test_compressed_input_errors_fail_closed_without_exposing_details(self):
        baseline = {"scanner_version": betterleaks_scan.VERSION, "approved": []}
        with patch.object(inspect_oci, "inspect", side_effect=zlib.error("synthetic-private-marker")):
            with self.assertRaisesRegex(
                oci.NormalizationError, "Scanner verification unavailable"
            ) as error:
                verify_scan.scan_and_verify(
                    self.source, self.candidate, self.validator, self.dockerfile,
                    self.base_manifest, self.base_config,
                    inspect_oci.ForbiddenScanner(["SYNTHETIC_FORBIDDEN_12345"]), baseline,
                    ["SYNTHETIC_FORBIDDEN_12345"], "podman",
                )
        self.assertNotIn("synthetic-private-marker", str(error.exception))

    @unittest.skipUnless(os.environ.get("BETTERLEAKS_TEST_IMAGE"), "BETTERLEAKS_TEST_IMAGE not supplied")
    def test_scans_and_attributes_the_same_staged_candidate(self):
        baseline = {"scanner_version": betterleaks_scan.VERSION, "approved": []}
        runtime = os.environ.get("BETTERLEAKS_TEST_RUNTIME", "docker")

        def scan():
            return verify_scan.scan_and_verify(
                self.source, self.candidate, self.validator, self.dockerfile,
                self.base_manifest, self.base_config,
                inspect_oci.ForbiddenScanner(["SYNTHETIC_FORBIDDEN_12345"]), baseline,
                ["SYNTHETIC_FORBIDDEN_12345"], runtime,
            )

        scan()
        token = "ghp_" + hashlib.sha256(b"synthetic scanner test").hexdigest()[:36]
        project, project_diff = layer({"app/project.txt": token})
        config = {
            **self.config,
            "rootfs": {
                "type": "layers", "diff_ids": [self.config["rootfs"]["diff_ids"][0], project_diff]
            },
        }
        create_candidate(self.source, image_config=config, sbom=self.sbom, image_layers=[
            (self.base_layer, LAYER_TYPE), (project, LAYER_TYPE)
        ])
        self.candidate.unlink()
        with tarfile.open(self.source, "r:") as archive:
            candidate = oci.Candidate(archive)
            layout, index, replacements = oci.prepare(candidate, self.validator)
            oci.write_candidate(candidate, layout, index, replacements, self.candidate)
        with self.assertRaises(oci.NormalizationError) as error:
            scan()
        self.assertNotIn(token, str(error.exception))

    @unittest.skipUnless(os.environ.get("BETTERLEAKS_TEST_IMAGE"), "BETTERLEAKS_TEST_IMAGE not supplied")
    def test_scans_exact_excepted_base_file_separately_and_blocks_project_override(self):
        token = "ghp_" + hashlib.sha256(b"synthetic base scanner test").hexdigest()[:36]
        assembly = b"MZ" + bytes(1024) + token.encode()
        base, base_diff = layer({"usr/lib/Library.Tar.dll": assembly})
        base_config = {"rootfs": {"type": "layers", "diff_ids": [base_diff]},
                       "history": [{"created_by": "base"}]}
        raw_config = oci.encode(base_config)
        manifest = oci.encode({
            "schemaVersion": 2, "layers": [{}],
            "config": {"digest": "sha256:" + hashlib.sha256(raw_config).hexdigest(),
                       "size": len(raw_config)},
        })
        self.base_config.write_bytes(raw_config)
        self.base_manifest.write_bytes(manifest)
        self.dockerfile.write_text(
            "FROM synthetic@sha256:" + hashlib.sha256(manifest).hexdigest() + " AS runtime\n",
            encoding="utf-8",
        )

        def candidate(project_files):
            project, project_diff = layer(project_files)
            config = {
                "rootfs": {"type": "layers", "diff_ids": [base_diff, project_diff]},
                "history": [{"created_by": "base"}, {"created_by": "project"}],
            }
            create_candidate(self.source, image_config=config, sbom=self.sbom, image_layers=[
                (base, LAYER_TYPE), (project, LAYER_TYPE)
            ])
            self.candidate.unlink()
            with tarfile.open(self.source, "r:") as archive:
                original = oci.Candidate(archive)
                layout, index, replacements = oci.prepare(original, self.validator)
                oci.write_candidate(original, layout, index, replacements, self.candidate)

        baseline = {"scanner_version": betterleaks_scan.VERSION, "approved": []}
        runtime = os.environ.get("BETTERLEAKS_TEST_RUNTIME", "docker")
        original_scan_file = betterleaks_scan.scan_file
        separate_reports = []

        def capture_file_scan(*args, **kwargs):
            result = original_scan_file(*args, **kwargs)
            separate_reports.append(result)
            return result

        def scan():
            return verify_scan.scan_and_verify(
                self.source, self.candidate, self.validator, self.dockerfile,
                self.base_manifest, self.base_config,
                inspect_oci.ForbiddenScanner(["SYNTHETIC_FORBIDDEN_12345"]), baseline,
                [token, "SYNTHETIC_FORBIDDEN_12345"], runtime,
            )

        with patch.object(verify_scan, "BASE_EXCEPTION", (base_diff, "/usr/lib/Library.Tar.dll")):
            candidate({"app/project.txt": "synthetic"})
            with patch.object(betterleaks_scan, "scan_file", side_effect=capture_file_scan):
                scan()
            self.assertTrue(any(finding.get("rule_id") == "github-pat"
                                for finding in separate_reports[0]["findings"]))
            candidate({"usr/lib/Library.Tar.dll": assembly, "app/project.txt": "synthetic"})
            with self.assertRaises(oci.NormalizationError) as error:
                scan()
            self.assertNotIn(token, str(error.exception))


if __name__ == "__main__":
    unittest.main()
