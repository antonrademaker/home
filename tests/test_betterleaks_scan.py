import copy
import json
from pathlib import Path
import subprocess
import sys
import traceback
import unittest
from unittest.mock import patch


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts" / "privacy"))
import betterleaks_scan as scanner


class BetterleaksScanTests(unittest.TestCase):
    def setUp(self):
        self.report = {
            "schema_version": "1",
            "scan": {
                "state": "complete",
                "betterleaks_version": scanner.VERSION,
                "source": {"type": "container", "targets": ["archive:/tmp/input.tar"]},
                "num_findings": 1,
            },
            "findings": [{"rule_id": "synthetic"}],
        }
        self.result = subprocess.CompletedProcess([], 1, b"", b"4:01PM WRN leaks found: 1\n")

    def validate(self, report=None, result=None):
        return scanner.validate_result(
            result or self.result,
            json.dumps(self.report if report is None else report).encode(),
            "/tmp/input.tar",
        )

    def test_accepts_complete_scan_without_exposing_findings(self):
        self.assertEqual(self.report, self.validate())

    def test_rejects_unexpected_diagnostics_or_exit_status(self):
        for result in (
            subprocess.CompletedProcess([], 1, b"private synthetic value", self.result.stderr),
            subprocess.CompletedProcess([], 1, b"", self.result.stderr + b"unexpected warning\n"),
            subprocess.CompletedProcess([], 0, b"", self.result.stderr),
            subprocess.CompletedProcess([], 2, b"", b""),
        ):
            with self.subTest(returncode=result.returncode, stderr=result.stderr):
                with self.assertRaises(scanner.NormalizationError) as error:
                    self.validate(result=result)
                self.assertNotIn("private synthetic value", str(error.exception))

    def test_rejects_incomplete_or_unbound_report(self):
        for field, value in (
            ("state", "incomplete"),
            ("betterleaks_version", "other"),
            ("source", {"type": "container", "targets": ["archive:/tmp/other.tar"]}),
            ("num_findings", 0),
        ):
            with self.subTest(field=field):
                report = copy.deepcopy(self.report)
                report["scan"][field] = value
                with self.assertRaises(scanner.NormalizationError):
                    self.validate(report)

    def test_runtime_failures_do_not_expose_command_arguments(self):
        sensitive = "synthetic-private-path"
        with patch.object(scanner.subprocess, "run", side_effect=subprocess.TimeoutExpired([sensitive], 1)):
            with self.assertRaises(scanner.NormalizationError) as error:
                scanner.run("docker", sensitive)
        self.assertNotIn(sensitive, "".join(traceback.format_exception(error.exception)))

    def test_refuses_to_start_if_staged_input_differs(self):
        commands = []

        def fake_run(runtime, *arguments):
            commands.append(arguments[0])
            output = b"a" * 64 + b"\n" if arguments[0] == "create" else b""
            return subprocess.CompletedProcess(arguments, 0, output, b"")

        with patch.object(scanner, "run", side_effect=fake_run), \
                patch.object(scanner, "file_digest", side_effect=[b"original", b"original", b"changed"]):
            with self.assertRaises(scanner.NormalizationError):
                scanner._scan_archive(Path("synthetic.tar"), "docker", "synthetic")
        self.assertNotIn("start", commands)
        self.assertEqual("rm", commands[-1])

    def test_scanner_configuration_has_identical_bytes_across_line_endings(self):
        config = "synthetic-rule\nsecond-line\n"
        captured = []
        original_write_text = Path.write_text

        def windows_write_text(path, data, encoding=None, errors=None, newline=None):
            return original_write_text(path, data, encoding=encoding, errors=errors, newline="\r\n")

        def fake_run(runtime, *arguments):
            if arguments[0] == "create":
                return subprocess.CompletedProcess(arguments, 0, b"a" * 64 + b"\n", b"")
            if arguments[0] == "cp" and isinstance(arguments[1], Path) and arguments[1].name == "scanner.toml":
                captured.append(arguments[1].read_bytes())
            if arguments[0] == "cp" and str(arguments[1]).endswith(":/tmp/report.json"):
                arguments[2].write_bytes(b"{}")
            return subprocess.CompletedProcess(arguments, 0, b"", b"")

        with patch.object(Path, "write_text", windows_write_text), \
                patch.object(scanner, "run", side_effect=fake_run), \
                patch.object(scanner, "file_digest", return_value=b"synthetic-digest"), \
                patch.object(scanner, "validate_result", return_value={}):
            scanner._scan_archive(Path("synthetic.tar"), "docker", config)
        self.assertEqual([config.encode("utf-8")], captured)


if __name__ == "__main__":
    unittest.main()
