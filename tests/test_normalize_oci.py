import gzip
import hashlib
import io
import json
import os
import sys
import tarfile
import tempfile
from pathlib import Path
import unittest


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts" / "privacy"))
import normalize_oci as oci
from test_normalize_spdx import FixtureValidator, fixture


def create_candidate(path, *, missing_provenance=False, wrong_subject=False, corrupt=False,
                     image_config=None, image_layers=None, sbom=None, provenance=None,
                     statement_types=None, statement_subjects=None, statement_annotations=None,
                     attestation_artifact_type="application/vnd.docker.attestation.manifest.v1+json"):
    blobs = {}

    def blob(value, media, **extra):
        raw = value if isinstance(value, bytes) else oci.encode(value)
        digest = hashlib.sha256(raw).hexdigest()
        blobs[digest] = raw
        return {"mediaType": media, "digest": "sha256:" + digest, "size": len(raw), **extra}

    image = blob({
        "schemaVersion": 2,
        "mediaType": oci.MANIFEST,
        "config": blob(image_config if image_config is not None else {}, oci.IMAGE_CONFIG),
        "layers": [blob(layer, media) for layer, media in (
            image_layers if image_layers is not None else [
                (b"synthetic-image-layer", "application/vnd.oci.image.layer.v1.tar")
            ]
        )],
    }, oci.MANIFEST, platform={"architecture": "amd64", "os": "linux"})
    attachments = []
    for kind, predicate in (
        (oci.SPDX, sbom if sbom is not None else fixture()),
        (oci.PROVENANCE, provenance if provenance is not None else {"synthetic": True}),
    ):
        if missing_provenance and kind == oci.PROVENANCE:
            continue
        attachments.append(blob({
            "_type": (statement_types or {}).get(kind, "https://in-toto.io/Statement/v1"),
            "predicateType": kind,
            "subject": (statement_subjects or {}).get(kind, []),
            "predicate": predicate,
        }, oci.ATTESTATION, annotations=(statement_annotations or {}).get(
            kind, {"in-toto.io/predicate-type": kind}
        )))
    subject = {k: image[k] for k in ("mediaType", "digest", "size")}
    if wrong_subject:
        subject["digest"] = "sha256:" + "0" * 64
    attestation_manifest = {
        "schemaVersion": 2,
        "mediaType": oci.MANIFEST,
        "config": blob({}, oci.EMPTY_CONFIG),
        "subject": subject,
        "layers": attachments,
    }
    if attestation_artifact_type is not None:
        attestation_manifest["artifactType"] = attestation_artifact_type
    attestation = blob(attestation_manifest, oci.MANIFEST, platform={
        "architecture": "unknown", "os": "unknown",
    }, annotations={
        "vnd.docker.reference.type": "attestation-manifest",
        "vnd.docker.reference.digest": image["digest"],
    })
    index = blob({"schemaVersion": 2, "manifests": [image, attestation]}, oci.INDEX)
    if corrupt:
        blobs[image["digest"][7:]] += b"x"

    with tarfile.open(path, "w") as archive:
        def add(name, raw):
            info = tarfile.TarInfo(name)
            info.size = len(raw)
            archive.addfile(info, io.BytesIO(raw))

        add("oci-layout", oci.encode({"imageLayoutVersion": "1.0.0"}))
        add("index.json", oci.encode({"schemaVersion": 2, "manifests": [index]}))
        for digest, raw in blobs.items():
            add("blobs/sha256/" + digest, raw)
    return image, attachments


def read_output(path):
    with tarfile.open(path, "r:") as archive:
        def blob(descriptor):
            raw = archive.extractfile("blobs/sha256/" + descriptor["digest"][7:]).read()
            assert hashlib.sha256(raw).hexdigest() == descriptor["digest"][7:]
            return json.loads(raw)

        root = json.load(archive.extractfile("index.json"))
        index = blob(root["manifests"][0])
        image, attestation = index["manifests"]
        manifest = blob(attestation)
        attachments = {blob(layer)["predicateType"]: (layer, blob(layer)) for layer in manifest["layers"]}
        blob_names = {member.name for member in archive if member.isfile() and member.name.startswith("blobs/sha256/")}
        return image, manifest, attachments, blob_names


class NormalizeOciTests(unittest.TestCase):
    def test_normalizes_and_rebinds_sbom_without_changing_image_or_provenance(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source, output, second = root / "source.tar", root / "output.tar", root / "second.tar"
            original_image, original_attachments = create_candidate(source)
            with tarfile.open(source, "r:") as archive:
                candidate = oci.Candidate(archive)
                layout, index, replacements = oci.prepare(candidate, FixtureValidator())
                oci.write_candidate(candidate, layout, index, replacements, output)
                oci.write_candidate(candidate, layout, index, replacements, second)
            self.assertEqual(output.read_bytes(), second.read_bytes())
            image, manifest, attachments, blob_names = read_output(output)
            self.assertEqual(original_image, image)
            self.assertEqual(image["digest"], manifest["subject"]["digest"])
            self.assertEqual(original_attachments[1]["digest"], attachments[oci.PROVENANCE][0]["digest"])
            self.assertNotEqual(original_attachments[0]["digest"], attachments[oci.SPDX][0]["digest"])
            self.assertNotIn("blobs/sha256/" + original_attachments[0]["digest"][7:], blob_names)
            self.assertNotIn("supplier", attachments[oci.SPDX][1]["predicate"]["packages"][0])
            self.assertEqual(fixture()["hasExtractedLicensingInfos"],
                             attachments[oci.SPDX][1]["predicate"]["hasExtractedLicensingInfos"])

    def test_normalizes_legacy_statements_without_changing_provenance(self):
        legacy_type = "https://in-toto.io/Statement/v0.1"
        with tempfile.TemporaryDirectory() as directory:
            source, output = Path(directory) / "source.tar", Path(directory) / "output.tar"
            original_image, original_attachments = create_candidate(
                source, statement_types={oci.SPDX: legacy_type, oci.PROVENANCE: legacy_type}
            )
            with tarfile.open(source, "r:") as archive:
                candidate = oci.Candidate(archive)
                layout, index, replacements = oci.prepare(candidate, FixtureValidator())
                oci.write_candidate(candidate, layout, index, replacements, output)
            image, manifest, attachments, _ = read_output(output)
            self.assertEqual(original_image, image)
            self.assertEqual(image["digest"], manifest["subject"]["digest"])
            self.assertEqual(legacy_type, attachments[oci.SPDX][1]["_type"])
            self.assertEqual(legacy_type, attachments[oci.PROVENANCE][1]["_type"])
            self.assertNotIn("supplier", attachments[oci.SPDX][1]["predicate"]["packages"][0])
            self.assertEqual(original_attachments[1]["digest"], attachments[oci.PROVENANCE][0]["digest"])

    def test_rejects_unsupported_statement_types(self):
        for statement_types in (
            {oci.SPDX: "https://in-toto.io/Statement/v0.2"},
            {oci.PROVENANCE: "https://in-toto.io/Statement/v0.2"},
        ):
            with self.subTest(statement_types=statement_types), tempfile.TemporaryDirectory() as directory:
                source = Path(directory) / "source.tar"
                create_candidate(source, statement_types=statement_types)
                with tarfile.open(source, "r:") as archive:
                    with self.assertRaisesRegex(oci.NormalizationError, "Unsupported attestation statement type"):
                        oci.prepare(oci.Candidate(archive), FixtureValidator())

    def test_distinguishes_unsupported_attestation_formats(self):
        variants = (
            ({"attestation_artifact_type": None}, "Unsupported attestation artifact type"),
            ({
                "statement_annotations": {
                    oci.SPDX: {"in-toto.io/predicate-type": oci.PROVENANCE},
                },
            }, "Attestation predicate annotation mismatch"),
        )
        for variant, reason in variants:
            with self.subTest(reason=reason), tempfile.TemporaryDirectory() as directory:
                source = Path(directory) / "source.tar"
                create_candidate(source, **variant)
                with tarfile.open(source, "r:") as archive:
                    with self.assertRaisesRegex(oci.NormalizationError, reason):
                        oci.prepare(oci.Candidate(archive), FixtureValidator())

    def test_rejects_legacy_statements_with_unbound_subjects(self):
        legacy_type = "https://in-toto.io/Statement/v0.1"
        for kind in (oci.SPDX, oci.PROVENANCE):
            with self.subTest(kind=kind), tempfile.TemporaryDirectory() as directory:
                source = Path(directory) / "source.tar"
                create_candidate(
                    source,
                    statement_types={oci.SPDX: legacy_type, oci.PROVENANCE: legacy_type},
                    statement_subjects={kind: [{"name": "unbound"}]},
                )
                with tarfile.open(source, "r:") as archive:
                    with self.assertRaisesRegex(oci.NormalizationError, "Unsupported attestation subject"):
                        oci.prepare(oci.Candidate(archive), FixtureValidator())

    def test_rejects_missing_attestations_bad_binding_and_corrupt_blobs(self):
        for variant in ({"missing_provenance": True}, {"wrong_subject": True}, {"corrupt": True}):
            with self.subTest(variant=variant), tempfile.TemporaryDirectory() as directory:
                source = Path(directory) / "source.tar"
                create_candidate(source, **variant)
                with tarfile.open(source, "r:") as archive:
                    with self.assertRaises(oci.NormalizationError):
                        oci.prepare(oci.Candidate(archive), FixtureValidator())

    def test_preserves_provenance_only_for_files_in_verified_image_layers(self):
        from test_inspect_oci import LAYER_TYPE, layer

        sbom = fixture()
        source_info = "Acquired from: /usr/share/example/component, /app/example/component"
        sbom["packages"][0]["sourceInfo"] = source_info
        image_layer, _ = layer({
            "usr/share/example/component": "synthetic",
            "app/example/component": "synthetic",
        })
        missing_layer, _ = layer({"usr/share/example/component": "synthetic"})
        symlink_buffer = io.BytesIO()
        with tarfile.open(fileobj=symlink_buffer, mode="w") as archive:
            for name in ("usr/share/example/component", "app/example/component"):
                item = tarfile.TarInfo(name)
                item.type = tarfile.SYMTYPE
                item.linkname = "/tmp/example"
                archive.addfile(item)
        symlink_layer = gzip.compress(symlink_buffer.getvalue(), mtime=0)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source, output = root / "source.tar", root / "output.tar"
            create_candidate(source, sbom=sbom, image_layers=[(image_layer, LAYER_TYPE)])
            with tarfile.open(source, "r:") as archive:
                candidate = oci.Candidate(archive)
                layout, index, replacements = oci.prepare(candidate, FixtureValidator())
                oci.write_candidate(candidate, layout, index, replacements, output)
            _, _, attachments, _ = read_output(output)
            self.assertEqual(source_info, attachments[oci.SPDX][1]["predicate"]["packages"][0]["sourceInfo"])

            missing = root / "missing.tar"
            create_candidate(missing, sbom=sbom, image_layers=[(missing_layer, LAYER_TYPE)])
            with tarfile.open(missing, "r:") as archive:
                with self.assertRaises(oci.NormalizationError):
                    oci.prepare(oci.Candidate(archive), FixtureValidator())

            symlinks = root / "symlinks.tar"
            create_candidate(symlinks, sbom=sbom, image_layers=[(symlink_layer, LAYER_TYPE)])
            with tarfile.open(symlinks, "r:") as archive:
                with self.assertRaises(oci.NormalizationError):
                    oci.prepare(oci.Candidate(archive), FixtureValidator())

    @unittest.skipUnless(os.environ.get("SPDX_SCHEMA_PATH"), "SPDX_SCHEMA_PATH not supplied")
    def test_normalizes_local_paths_and_contributors_in_schema_valid_oci_attestation(self):
        sbom = fixture()
        sbom["packages"][0]["downloadLocation"] = "https://example.invalid/component.tar.gz"
        sbom["packages"][0]["sourceInfo"] = "/tmp/example/source"
        sbom["files"] = [{
            "SPDXID": "SPDXRef-File",
            "fileName": "usr/share/example/file",
            "checksums": [{"algorithm": "SHA256", "checksumValue": "b" * 64}],
            "fileContributors": ["Person: Example Author"],
        }]
        with tempfile.TemporaryDirectory() as directory:
            source, output = Path(directory) / "source.tar", Path(directory) / "output.tar"
            original_image, original_attachments = create_candidate(source, sbom=sbom)
            validator = oci.load_schema(Path(os.environ["SPDX_SCHEMA_PATH"]))
            with tarfile.open(source, "r:") as archive:
                candidate = oci.Candidate(archive)
                layout, root, replacements = oci.prepare(candidate, validator)
                oci.write_candidate(candidate, layout, root, replacements, output)
            image, _, attachments, _ = read_output(output)
            result = attachments[oci.SPDX][1]["predicate"]
            self.assertTrue(validator.is_valid(result))
            self.assertEqual(original_image, image)
            self.assertEqual(original_attachments[1]["digest"], attachments[oci.PROVENANCE][0]["digest"])
            self.assertNotIn("sourceInfo", result["packages"][0])
            self.assertNotIn("fileContributors", result["files"][0])
            self.assertEqual(sbom["packages"][0]["checksums"], result["packages"][0]["checksums"])
            self.assertEqual(sbom["files"][0]["checksums"], result["files"][0]["checksums"])


if __name__ == "__main__":
    unittest.main()
