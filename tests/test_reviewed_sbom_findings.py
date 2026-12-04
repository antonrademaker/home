import copy
import hashlib
import json
import sys
from pathlib import Path
import unittest


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts" / "privacy"))
import normalize_oci as oci
import reviewed_sbom_findings as review


class ReviewedSbomFindingsTests(unittest.TestCase):
    def setUp(self):
        self.reference = "cpe:2.3:a:example:synthetic:1.0:*:*:*:*:*:*:*"
        self.statement = {
            "predicateType": oci.SPDX,
            "predicate": {"packages": [{"externalRefs": [{
                "referenceCategory": "SECURITY",
                "referenceType": "cpe23Type",
                "referenceLocator": self.reference,
            }]}]},
        }
        self.raw = oci.encode(self.statement)
        self.digest = "sha256:" + hashlib.sha256(self.raw).hexdigest()
        line = next(iter(review.decoded_cpe_lines(oci.decode(self.raw))))
        self.finding = {
            "rule_id": "generic-password",
            "rule_hash": "a" * 64,
            "match": {"fingerprint": "b" * 64},
            "attributes": {
                "resource": "container.artifact",
                "container.layer_digest": self.digest,
                "container.representation": "decoded",
            },
            "location": {
                "path": "@artifact/" + self.digest + "#decoded",
                "start_line": line,
                "end_line": line,
            },
        }
        self.report = {"schema_version": "1", "scan": {
            "state": "complete", "betterleaks_version": "synthetic", "num_findings": 1,
        }, "findings": [self.finding]}
        self.baseline = {"scanner_version": "synthetic", "approved": [{
            "rule": "generic-password",
            "rule_hash": "a" * 64,
            "reference_sha256": hashlib.sha256(self.reference.encode()).hexdigest(),
            "match_fingerprint": "b" * 64,
        }]}

    def assess(self):
        return review.approved_indexes(self.report, self.raw, self.digest, self.baseline)

    def test_approves_only_the_exact_reviewed_sbom_match(self):
        self.assertEqual(frozenset({0}), self.assess())
        for field, replacement in (("rule_id", "other"), ("rule_hash", "c" * 64)):
            with self.subTest(field=field):
                original = self.finding[field]
                self.finding[field] = replacement
                self.assertEqual(frozenset(), self.assess())
                self.finding[field] = original
        self.finding["match"]["fingerprint"] = "d" * 64
        self.assertEqual(frozenset(), self.assess())

    def test_does_not_approve_another_artifact_or_location(self):
        for field, replacement in (
            ("resource", "container.file"),
            ("container.layer_digest", "sha256:" + "0" * 64),
            ("container.representation", "json"),
        ):
            with self.subTest(field=field):
                original = self.finding["attributes"][field]
                self.finding["attributes"][field] = replacement
                self.assertEqual(frozenset(), self.assess())
                self.finding["attributes"][field] = original
        self.finding["location"]["start_line"] += 1
        self.assertEqual(frozenset(), self.assess())

    def test_changed_reference_is_not_approved(self):
        self.statement["predicate"]["packages"][0]["externalRefs"][0]["referenceLocator"] += "x"
        self.raw = oci.encode(self.statement)
        self.digest = "sha256:" + hashlib.sha256(self.raw).hexdigest()
        self.finding["attributes"]["container.layer_digest"] = self.digest
        self.finding["location"]["path"] = "@artifact/" + self.digest + "#decoded"
        self.assertEqual(frozenset(), self.assess())

    def test_rejects_incomplete_scans_and_invalid_baselines(self):
        self.report["scan"]["state"] = "incomplete"
        with self.assertRaises(oci.NormalizationError):
            self.assess()
        self.report["scan"]["state"] = "complete"
        self.baseline["approved"].append(copy.deepcopy(self.baseline["approved"][0]))
        with self.assertRaises(oci.NormalizationError):
            self.assess()

    def test_rejects_statement_digest_mismatch(self):
        with self.assertRaises(oci.NormalizationError):
            review.approved_indexes(self.report, self.raw + b" ", self.digest, self.baseline)

    def test_committed_approvals_do_not_waive_an_unrelated_finding(self):
        baseline_path = Path(review.__file__).with_name("reviewed_sbom_findings.json")
        baseline = json.loads(baseline_path.read_text(encoding="utf-8"))
        self.report["scan"]["betterleaks_version"] = baseline["scanner_version"]
        self.assertEqual(frozenset(), review.approved_indexes(
            self.report, self.raw, self.digest, baseline
        ))


if __name__ == "__main__":
    unittest.main()
