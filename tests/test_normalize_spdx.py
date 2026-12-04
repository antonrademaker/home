import copy
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


spec = importlib.util.spec_from_file_location(
    "normalize_spdx", Path(__file__).resolve().parents[1] / "scripts" / "privacy" / "normalize_spdx.py"
)
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class FixtureValidator:
    def is_valid(self, document):
        return bool(document["creationInfo"]["creators"])


def fixture():
    return {
        "SPDXID": "SPDXRef-DOCUMENT",
        "dataLicense": "CC0-1.0",
        "name": "synthetic",
        "spdxVersion": "SPDX-2.3",
        "documentNamespace": "https://example.invalid/sbom/example",
        "creationInfo": {
            "created": "2026-01-01T00:00:00Z",
            "creators": ["Tool: Synthetic Scanner", "Person: Example Author (author@example.invalid)"],
        },
        "packages": [{
            "SPDXID": "SPDXRef-Example",
            "name": "example-component",
            "downloadLocation": "NOASSERTION",
            "versionInfo": "1.0",
            "supplier": "Person: Example Author (author@example.invalid)",
            "originator": "Organization: Example Project (contact@example.invalid)",
            "checksums": [{"algorithm": "SHA256", "checksumValue": "a" * 64}],
            "licenseDeclared": "MIT",
            "externalRefs": [{
                "referenceCategory": "PACKAGE-MANAGER",
                "referenceType": "purl",
                "referenceLocator": "pkg:generic/example@1.0",
            }],
        }],
        "hasExtractedLicensingInfos": [{"licenseId": "LicenseRef-Example", "extractedText": "Synthetic license notice"}],
    }


class NormalizeSpdxTests(unittest.TestCase):
    def setUp(self):
        self.validator = FixtureValidator()

    def test_removes_personal_contacts_without_losing_component_data(self):
        source = fixture()
        original = copy.deepcopy(source)
        result = module.normalize(source, self.validator)
        expected = copy.deepcopy(original)
        del expected["packages"][0]["supplier"]
        expected["packages"][0]["originator"] = "Organization: Example Project"
        expected["creationInfo"]["creators"] = ["Tool: Synthetic Scanner"]
        self.assertEqual(expected, result)
        self.assertEqual(original, source)
        self.assertEqual(result, module.normalize(source, self.validator))

    def test_fails_when_removing_the_only_creator_would_make_document_invalid(self):
        source = fixture()
        source["creationInfo"]["creators"] = ["Person: Example Author"]
        with self.assertRaises(module.NormalizationError):
            module.normalize(source, self.validator)

    def test_fails_without_exposing_unhandled_private_values(self):
        for field in ("comment", "sourceInfo"):
            with self.subTest(field=field):
                source = fixture()
                source["packages"][0][field] = "private@example.invalid"
                with self.assertRaises(module.NormalizationError) as error:
                    module.normalize(source, self.validator)
                self.assertNotIn("private@example.invalid", str(error.exception))

    def test_rejects_unhandled_machine_path_and_contributors(self):
        for key, value in (
            ("sourceInfo", "C:\\Users\\Example\\source"),
            ("sourceInfo", "file:///home/example/source"),
            ("sourceInfo", "source at /home/example/source"),
            ("sourceInfo", "source at /tmp/example/source"),
            ("sourceInfo", "source at /srv/example/source"),
            ("sourceInfo", "source at /usr/lib/example/source"),
            ("sourceInfo", "\\\\example\\source"),
            ("comment", "created in /var/tmp/example/source"),
            ("comment", "created in /mnt/example/source"),
            ("sourceInfo", "author Person: Example Author"),
            ("fileContributors", ["Example Author"]),
        ):
            with self.subTest(key=key):
                source = fixture()
                if key != "fileContributors":
                    source["packages"][0][key] = value
                else:
                    source["files"] = [{key: value}]
                with self.assertRaises(module.NormalizationError):
                    module.normalize(source, self.validator)

    def test_removes_redundant_local_source_path_and_personal_contributor(self):
        for path in ("C:\\Users\\Example\\source", "/home/example/source", "/tmp/example/source",
                     "/srv/example/source", "\\\\example\\source", "file:///home/example/source"):
            with self.subTest(path=path):
                source = fixture()
                source["packages"][0]["downloadLocation"] = "https://example.invalid/component.tar.gz"
                source["packages"][0]["sourceInfo"] = path
                source["files"] = [{
                    "SPDXID": "SPDXRef-File",
                    "fileName": "usr/share/example/file",
                    "checksums": [{"algorithm": "SHA256", "checksumValue": "b" * 64}],
                    "fileContributors": [
                        "Person: Example Author",
                        "Organization: Example Project (contact@example.invalid)",
                    ],
                }]
                expected = copy.deepcopy(source)
                del expected["packages"][0]["sourceInfo"]
                del expected["packages"][0]["supplier"]
                expected["packages"][0]["originator"] = "Organization: Example Project"
                expected["creationInfo"]["creators"] = ["Tool: Synthetic Scanner"]
                expected["files"][0]["fileContributors"] = ["Organization: Example Project"]
                self.assertEqual(expected, module.normalize(source, self.validator))

    def test_rejects_a_local_source_path_without_independent_remote_provenance(self):
        for location in ("NOASSERTION", "file:///home/example/source",
                         "https://localhost/source", "https://localhost./source", "https://127.0.0.1/source",
                         "https://[::1]/source", "https://user:pass@example.invalid/source"):
            with self.subTest(location=location):
                source = fixture()
                source["packages"][0]["downloadLocation"] = location
                source["packages"][0]["sourceInfo"] = "/tmp/example/source"
                with self.assertRaises(module.NormalizationError):
                    module.normalize(source, self.validator)

    def test_rejects_malformed_remote_source_location(self):
        source = fixture()
        source["packages"][0]["downloadLocation"] = "https://example.invalid:bad/source"
        source["packages"][0]["sourceInfo"] = "/home/example/source"
        with self.assertRaises(module.NormalizationError):
            module.normalize(source, self.validator)

    def test_rejects_duplicate_component_identifiers(self):
        source = fixture()
        source["packages"].append(copy.deepcopy(source["packages"][0]))
        with self.assertRaises(module.NormalizationError):
            module.normalize(source, self.validator)

    def test_retains_container_relative_paths(self):
        source = fixture()
        source["files"] = [{"fileName": "usr/share/example/home/en"}]
        self.assertEqual(source["files"], module.normalize(source, self.validator)["files"])

    def test_retains_remote_source_provenance(self):
        source = fixture()
        source["packages"][0]["sourceInfo"] = "Source: https://example.invalid/component"
        self.assertEqual(source["packages"][0]["sourceInfo"],
                         module.normalize(source, self.validator)["packages"][0]["sourceInfo"])

    @unittest.skipUnless(os.environ.get("SPDX_SCHEMA_PATH"), "SPDX_SCHEMA_PATH not supplied")
    def test_cli_validates_schema_and_does_not_replace_an_existing_output(self):
        schema = os.environ["SPDX_SCHEMA_PATH"]
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / "source.json"
            output = Path(directory) / "result.json"
            document = fixture()
            document["packages"][0]["downloadLocation"] = "https://example.invalid/component.tar.gz"
            document["packages"][0]["sourceInfo"] = "/home/example/source"
            document["files"] = [{
                "SPDXID": "SPDXRef-File",
                "fileName": "usr/share/example/file",
                "checksums": [{"algorithm": "SHA256", "checksumValue": "b" * 64}],
                "fileContributors": ["Person: Example Author"],
            }]
            source.write_text(json.dumps(document), encoding="utf-8")
            command = [
                sys.executable, module.__file__, "--source", str(source),
                "--schema", schema, "--output", str(output),
            ]
            result = subprocess.run(command, capture_output=True, text=True, check=False)
            self.assertEqual(0, result.returncode, result.stderr)
            normalized = json.loads(output.read_text(encoding="utf-8"))
            self.assertNotIn("supplier", normalized["packages"][0])
            self.assertNotIn("sourceInfo", normalized["packages"][0])
            self.assertNotIn("fileContributors", normalized["files"][0])
            first = output.read_bytes()
            result = subprocess.run(command, capture_output=True, text=True, check=False)
            self.assertNotEqual(0, result.returncode)
            self.assertEqual(first, output.read_bytes())
            self.assertNotIn("author@example.invalid", result.stderr)

    @unittest.skipUnless(os.environ.get("SPDX_SCHEMA_PATH"), "SPDX_SCHEMA_PATH not supplied")
    def test_cli_rejects_duplicate_fields_without_printing_values(self):
        schema = os.environ["SPDX_SCHEMA_PATH"]
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / "source.json"
            output = Path(directory) / "result.json"
            source.write_text('{"name":"private@example.invalid","name":"duplicate"}', encoding="utf-8")
            result = subprocess.run(
                [sys.executable, module.__file__, "--source", str(source), "--schema", schema, "--output", str(output)],
                capture_output=True, text=True, check=False,
            )
            self.assertNotEqual(0, result.returncode)
            self.assertFalse(output.exists())
            self.assertNotIn("private@example.invalid", result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
