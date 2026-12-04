import gzip
import io
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import unittest
import zipfile

from test_inspect_oci import LAYER_TYPE, layer
from test_normalize_oci import create_candidate
from test_normalize_spdx import fixture
import betterleaks_scan
import verify_scan


MARKER = "SYNTHETIC_PRIVACY_CANARY_239A"


@unittest.skipUnless(os.environ.get("BETTERLEAKS_TEST_IMAGE"), "BETTERLEAKS_TEST_IMAGE not supplied")
class BetterleaksContainerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.runtime = os.environ.get("BETTERLEAKS_TEST_RUNTIME", "docker")
        cls.image = os.environ["BETTERLEAKS_TEST_IMAGE"]
        if not re.fullmatch(r".+@sha256:[0-9a-f]{64}", cls.image):
            raise RuntimeError("Scanner test image must be pinned by digest")
        result = cls.run_runtime(
            "run", "--rm", "--network", "none", "--pull", "never", cls.image, "config", "show"
        )
        if result.returncode:
            raise RuntimeError("Cannot read scanner test configuration")
        config, count = re.subn(
            r"(?ms)^prefilter = '''.*?'''", "prefilter = 'false'", result.stdout.decode("utf-8"), count=1
        )
        if count != 1:
            raise RuntimeError("Unexpected scanner test configuration")
        cls.config = config + (
            '\n[[rules]]\nid = "synthetic-canary"\n'
            'description = "Synthetic forbidden value"\nregex = "' + MARKER + '"\n'
        )

    @classmethod
    def run_runtime(cls, *args):
        return subprocess.run(
            [cls.runtime, *map(str, args)], capture_output=True, check=False, timeout=180
        )

    def scan(self, source, directory, *, config_text=None, standalone=False):
        config = directory / "scanner.toml"
        report = directory / "report.json"
        config.write_text(self.config if config_text is None else config_text, encoding="utf-8")
        input_path = "/tmp/input.bin" if standalone else "/tmp/input.tar"
        command = ("filesystem", input_path) if standalone else ("container", "--archive", input_path)
        created = self.run_runtime(
            "create", "--network", "none", "--pull", "never", self.image, *command,
            "--config", "/tmp/scanner.toml",
            "--redact", "--silent", "--no-allow-signatures", "--validate=false", "--analyze=false",
            "--output", "/tmp/report.json",
        )
        self.assertEqual(0, created.returncode, "Scanner container creation failed")
        container = created.stdout.decode("ascii").strip()
        try:
            for path, target in ((source, input_path), (config, "/tmp/scanner.toml")):
                copied = self.run_runtime("cp", path, container + ":" + target)
                self.assertEqual(0, copied.returncode, "Scanner test input staging failed")
            result = self.run_runtime("start", "--attach", container)
            copied = self.run_runtime("cp", container + ":/tmp/report.json", report)
            self.assertEqual(0, copied.returncode, "Scanner test report unavailable")
            raw = report.read_bytes()
            for output in (result.stdout, result.stderr, raw):
                self.assertNotIn(MARKER.encode(), output)
            return result.returncode, json.loads(raw)
        finally:
            removed = self.run_runtime("rm", "-f", container)
            self.assertEqual(0, removed.returncode, "Scanner test container cleanup failed")

    def test_detects_synthetic_values_across_layers_and_metadata(self):
        archive = io.BytesIO()
        with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as zipped:
            zipped.writestr("index.js", MARKER)
        base, base_diff = layer({"base.txt": "synthetic"})
        project, project_diff = layer({
            "app/frontend.js.gz": gzip.compress(MARKER.encode(), mtime=0),
            "app/frontend.zip": archive.getvalue(),
            "app/removed.bin": MARKER,
        })
        deletion, deletion_diff = layer({"app/.wh.removed.bin": ""})
        config = {
            "architecture": "amd64", "os": "linux",
            "rootfs": {"type": "layers", "diff_ids": [base_diff, project_diff, deletion_diff]},
            "config": {"Labels": {"synthetic": MARKER}},
            "history": [{"created_by": "base"}, {"created_by": MARKER}, {"created_by": "delete"}],
        }
        sbom = fixture()
        sbom["packages"][0]["name"] = MARKER
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            source = directory / "input.tar"
            _, attachments = create_candidate(
                source, image_config=config,
                image_layers=[(base, LAYER_TYPE), (project, LAYER_TYPE), (deletion, LAYER_TYPE)],
                sbom=sbom, provenance={"synthetic": MARKER},
            )
            status, report = self.scan(source, directory)
        self.assertNotEqual(0, status)
        self.assertEqual("complete", report["scan"]["state"])
        findings = [item for item in report["findings"] if item.get("rule_id") == "synthetic-canary"]
        paths = {item["location"]["path"] for item in findings}
        self.assertIn("@config", paths)
        self.assertIn("@history/1", paths)
        self.assertTrue(any("frontend.js.gz" in path for path in paths))
        self.assertTrue(any("frontend.zip" in path for path in paths))
        self.assertTrue(any(
            item["location"]["path"] == "/app/removed.bin"
            and item["attributes"].get("container.path_state") == "deleted"
            for item in findings
        ))
        self.assertTrue({item["digest"] for item in attachments}.issubset({
            item["attributes"].get("container.layer_digest") for item in findings
        }))

    def test_base_file_exception_does_not_hide_project_file_or_separate_scan(self):
        base, base_diff = layer({"app/synthetic.bin": MARKER, "app/other.bin": MARKER})
        project, project_diff = layer({"app/synthetic.bin": MARKER, "app/other.txt": "synthetic"})
        config = {
            "architecture": "amd64", "os": "linux",
            "rootfs": {"type": "layers", "diff_ids": [base_diff, project_diff]},
            "history": [{"created_by": MARKER}, {"created_by": "project"}],
        }
        prefilter = (
            'prefilter = \'\'\'attributes["resource"] == "container.file" && '
            f'attributes["container.diff_id"] == "{base_diff}" && '
            'attributes["path"] == "/app/synthetic.bin"\'\'\''
        )
        scanner_config = self.config.replace("prefilter = 'false'", prefilter, 1)
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            source = directory / "input.tar"
            create_candidate(source, image_config=config, image_layers=[
                (base, LAYER_TYPE), (project, LAYER_TYPE)
            ])
            status, report = self.scan(source, directory, config_text=scanner_config)
            separate = directory / "separate"
            separate.mkdir()
            binary = separate / "neutral.bin"
            binary.write_bytes(MARKER.encode())
            separate_status, separate_report = self.scan(binary, separate, standalone=True)

        self.assertNotEqual(0, status)
        self.assertEqual("complete", report["scan"]["state"])
        findings = [item for item in report["findings"] if item.get("rule_id") == "synthetic-canary"]
        self.assertEqual(
            [project_diff],
            [item["attributes"]["container.diff_id"] for item in findings
             if item["location"]["path"] == "/app/synthetic.bin"],
        )
        self.assertTrue(any(item["location"]["path"] == "/app/other.bin"
                            and item["attributes"]["container.diff_id"] == base_diff
                            for item in findings))
        self.assertTrue(any(item["location"]["path"] == "@history/0" for item in findings))
        self.assertNotEqual(0, separate_status)
        self.assertEqual("complete", separate_report["scan"]["state"])
        self.assertTrue(any(item.get("rule_id") == "synthetic-canary"
                            for item in separate_report["findings"]))

    def test_tar_named_base_assembly_requires_separate_scan(self):
        assembly = b"MZ" + bytes(1024) + MARKER.encode()
        base, base_diff = layer({"usr/lib/Library.Tar.dll": assembly})
        config = {
            "architecture": "amd64", "os": "linux",
            "rootfs": {"type": "layers", "diff_ids": [base_diff]},
            "history": [{"created_by": "base"}],
        }
        prefilter = (
            'prefilter = \'\'\'attributes["resource"] == "container.file" && '
            f'attributes["container.diff_id"] == "{base_diff}" && '
            'attributes["path"] == "/usr/lib/Library.Tar.dll"\'\'\''
        )
        scanner_config = self.config.replace("prefilter = 'false'", prefilter, 1)
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            source = directory / "input.tar"
            create_candidate(source, image_config=config, image_layers=[(base, LAYER_TYPE)])
            original_status, original = self.scan(source, directory)
            excepted_status, excepted = self.scan(source, directory, config_text=scanner_config)
            separate = directory / "separate"
            separate.mkdir()
            binary = separate / "neutral.bin"
            binary.write_bytes(assembly)
            separate_status, separate_report = self.scan(binary, separate, standalone=True)
            project, project_diff = layer({"usr/lib/Library.Tar.dll": assembly, "project.txt": "synthetic"})
            project_config = {
                **config, "rootfs": {"type": "layers", "diff_ids": [base_diff, project_diff]},
                "history": [{"created_by": "base"}, {"created_by": "project"}],
            }
            project_dir = directory / "project"
            project_dir.mkdir()
            project_source = project_dir / "input.tar"
            create_candidate(project_source, image_config=project_config, image_layers=[
                (base, LAYER_TYPE), (project, LAYER_TYPE)
            ])
            project_status, project_report = self.scan(project_source, project_dir, config_text=scanner_config)

        self.assertNotEqual(0, original_status)
        self.assertEqual("incomplete", original["scan"]["state"])
        self.assertEqual(0, excepted_status)
        self.assertEqual("complete", excepted["scan"]["state"])
        self.assertNotEqual(0, separate_status)
        self.assertEqual("complete", separate_report["scan"]["state"])
        self.assertTrue(any(item.get("rule_id") == "synthetic-canary"
                            for item in separate_report["findings"]))
        self.assertNotEqual(0, project_status)
        self.assertEqual("incomplete", project_report["scan"]["state"])

    def test_corrupt_archive_is_incomplete(self):
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            source = directory / "input.tar"
            create_candidate(source, corrupt=True)
            status, report = self.scan(source, directory)
        self.assertNotEqual(0, status)
        self.assertEqual("incomplete", report["scan"]["state"])

    def test_scanner_runner_accepts_complete_results_and_rejects_incomplete_scans(self):
        for value in ("synthetic", MARKER):
            with self.subTest(finding=value == MARKER), tempfile.TemporaryDirectory() as temporary:
                directory = Path(temporary)
                source = directory / "input.tar"
                image_layer, diff = layer({"app/example.bin": value})
                config = {
                    "architecture": "amd64", "os": "linux",
                    "rootfs": {"type": "layers", "diff_ids": [diff]},
                    "history": [{"created_by": "synthetic"}],
                }
                create_candidate(source, image_config=config, image_layers=[(image_layer, LAYER_TYPE)])
                report = (betterleaks_scan._scan_archive(source, self.runtime, self.config)
                          if value == MARKER else betterleaks_scan.scan_archive(source, self.runtime))
                self.assertEqual(value == MARKER, bool(report["findings"]))
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "input.tar"
            create_candidate(source, corrupt=True)
            with self.assertRaises(betterleaks_scan.NormalizationError) as error:
                betterleaks_scan._scan_archive(source, self.runtime, self.config)
            self.assertNotIn(MARKER, str(error.exception))

    def test_reviewed_rule_hashes_match_production_scanner_configuration(self):
        self.assertEqual(self.image, betterleaks_scan.IMAGE, "Scanner test and gate images differ")
        privacy = Path(__file__).resolve().parents[1] / "scripts" / "privacy"
        baseline = json.loads((privacy / "reviewed_sbom_findings.json").read_bytes())
        values = json.loads((privacy / "forbidden_values.json").read_bytes())
        self.assertEqual(betterleaks_scan.VERSION, baseline["scanner_version"])
        if not baseline["approved"]:
            self.skipTest("There are no reviewed SBOM findings to compare")
        expected = {entry["rule_hash"] for entry in baseline["approved"]}
        config = betterleaks_scan.scanner_config(self.runtime, values)
        with tempfile.TemporaryDirectory() as temporary:
            source = Path(temporary) / "synthetic.txt"
            value = "SYNTHETIC_SCANNER_RULE_TEST_9876543210"
            source.write_bytes(f'password = "{value}"\n'.encode("utf-8"))
            for name, scanner_config in (
                ("standard", config),
                ("base exception", verify_scan.exception_config(config)),
            ):
                with self.subTest(configuration=name):
                    report = betterleaks_scan._scan(
                        source, self.runtime, scanner_config, filesystem=True
                    )
                    findings = [
                        item["rule_hash"] for item in report["findings"]
                        if item.get("rule_id") == "generic-password"
                    ]
                    self.assertTrue(findings, "Synthetic scanner finding was not detected")
                    self.assertEqual(
                        expected, set(findings),
                        "Reviewed SBOM scanner rule hashes differ from the production scanner",
                    )

    def test_excessively_nested_frontend_archive_is_incomplete(self):
        content = MARKER.encode()
        for depth in range(9):
            output = io.BytesIO()
            with zipfile.ZipFile(output, "w", compression=zipfile.ZIP_DEFLATED) as archive:
                archive.writestr("index.js" if depth == 0 else "nested.zip", content)
            content = output.getvalue()
        frontend, diff = layer({"app/frontend.zip": content})
        config = {
            "architecture": "amd64", "os": "linux",
            "rootfs": {"type": "layers", "diff_ids": [diff]},
            "history": [{"created_by": "synthetic"}],
        }
        with tempfile.TemporaryDirectory() as temporary:
            directory = Path(temporary)
            source = directory / "input.tar"
            create_candidate(source, image_config=config, image_layers=[(frontend, LAYER_TYPE)])
            status, report = self.scan(source, directory)
        self.assertNotEqual(0, status)
        self.assertEqual("incomplete", report["scan"]["state"])


if __name__ == "__main__":
    unittest.main()
