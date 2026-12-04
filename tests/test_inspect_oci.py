import copy
import gzip
import hashlib
import io
import sys
import tarfile
import tempfile
from pathlib import Path
import unittest


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts" / "privacy"))
import inspect_oci as inspector
import normalize_oci as oci
from test_normalize_oci import create_candidate
from test_normalize_spdx import FixtureValidator, fixture


MARKER = "SYNTHETIC_PRIVATE_VALUE_0123456789"
PRIVATE_METADATA = "synthetic-person@example.invalid"
PRIVATE_PATH = "C:\\Users\\Synthetic\\source"
LAYER_TYPE = "application/vnd.oci.image.layer.v1.tar+gzip"


def layer(files):
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w") as archive:
        for name, content in files.items():
            content = content.encode() if isinstance(content, str) else content
            info = tarfile.TarInfo(name)
            info.size = len(content)
            archive.addfile(info, io.BytesIO(content))
    raw = buffer.getvalue()
    return gzip.compress(raw, mtime=0), "sha256:" + hashlib.sha256(raw).hexdigest()


class InspectOciTests(unittest.TestCase):
    def run_inspection(self, surface=None, *, invalid_diff=False):
        base_layer, base_diff = layer({"upstream.txt": MARKER})
        files = {"app/index.html": MARKER if surface == "frontend" else "synthetic"}
        if surface == "deleted":
            files["app/deleted.txt"] = MARKER
        project_layer, project_diff = layer(files)
        whiteout, whiteout_diff = layer({"app/.wh.deleted.txt": ""})
        base_config = {
            "rootfs": {"type": "layers", "diff_ids": [base_diff]},
            "history": [{"created_by": MARKER}],
            "config": {"Labels": {"upstream": MARKER, "upstream-contact": PRIVATE_METADATA}},
        }
        config = {
            "rootfs": {"type": "layers", "diff_ids": [
                base_diff, "sha256:" + "0" * 64 if invalid_diff else project_diff, whiteout_diff
            ]},
            "history": [*base_config["history"], {
                "created_by": (MARKER if surface == "history" else
                               PRIVATE_METADATA if surface == "private-history" else "synthetic")
            }],
            "config": {"Labels": {
                "upstream": MARKER,
                "upstream-contact": PRIVATE_METADATA,
                "project": (MARKER if surface == "config" else
                            PRIVATE_METADATA if surface == "private-config" else
                            PRIVATE_PATH if surface == "private-path" else "synthetic"),
            }},
        }
        sbom = fixture()
        if surface == "sbom":
            sbom["packages"][0]["name"] = MARKER
        provenance = {"synthetic": (MARKER if surface == "provenance" else
                                    PRIVATE_METADATA if surface == "private-provenance" else True)}
        if surface == "private-key":
            provenance[PRIVATE_METADATA] = "synthetic"
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / "source.tar"
            output = Path(directory) / "normalized.tar"
            create_candidate(source, image_config=config, image_layers=[
                (base_layer, LAYER_TYPE), (project_layer, LAYER_TYPE), (whiteout, LAYER_TYPE)
            ], sbom=sbom, provenance=provenance)
            validator = FixtureValidator()
            with tarfile.open(source, "r:") as archive:
                candidate = oci.Candidate(archive)
                layout, root, replacements = oci.prepare(candidate, validator)
                oci.write_candidate(candidate, layout, root, replacements, output)
            with tarfile.open(source, "r:") as original, tarfile.open(output, "r:") as normalized:
                inspector.inspect(
                    oci.Candidate(original), oci.Candidate(normalized), validator,
                    {"layers": [{}]}, base_config, inspector.ForbiddenScanner([MARKER]),
                )

    def test_upstream_data_is_not_attributed_to_project(self):
        self.run_inspection()

    def test_detects_project_leaks_without_printing_values(self):
        for surface in ("frontend", "deleted", "history", "config", "provenance", "sbom"):
            with self.subTest(surface=surface):
                with self.assertRaises(oci.NormalizationError) as error:
                    self.run_inspection(surface)
                self.assertNotIn(MARKER, str(error.exception))

    def test_rejects_bad_uncompressed_layer_digest(self):
        with self.assertRaises(oci.NormalizationError):
            self.run_inspection(invalid_diff=True)

    def test_rejects_private_project_metadata_without_exposing_values(self):
        for surface in ("private-config", "private-history", "private-provenance", "private-key", "private-path"):
            with self.subTest(surface=surface):
                with self.assertRaises(oci.NormalizationError) as error:
                    self.run_inspection(surface)
                self.assertNotIn(PRIVATE_METADATA, str(error.exception))
                self.assertNotIn(PRIVATE_PATH, str(error.exception))

    def test_detects_value_split_across_chunks(self):
        with self.assertRaises(oci.NormalizationError):
            inspector.ForbiddenScanner([MARKER]).scan([MARKER[:12].encode(), MARKER[12:].encode()])

    def test_base_manifest_and_config_must_match_pinned_digests(self):
        config = oci.encode({"rootfs": {"diff_ids": []}, "history": []})
        manifest = oci.encode({
            "schemaVersion": 2,
            "config": {"digest": "sha256:" + hashlib.sha256(config).hexdigest(), "size": len(config)},
            "layers": [],
        })
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            dockerfile, manifest_file, config_file = (root / name for name in (
                "Dockerfile", "manifest.json", "config.json"
            ))
            dockerfile.write_text(
                "FROM example.invalid/base@sha256:" + hashlib.sha256(manifest).hexdigest() + " AS runtime\n",
                encoding="utf-8",
            )
            manifest_file.write_bytes(manifest)
            config_file.write_bytes(config)
            inspector.trusted_base(dockerfile, manifest_file, config_file)
            config_file.write_bytes(config + b" ")
            with self.assertRaises(oci.NormalizationError):
                inspector.trusted_base(dockerfile, manifest_file, config_file)
            config_file.write_bytes(config)
            manifest_file.write_bytes(manifest + b" ")
            with self.assertRaises(oci.NormalizationError):
                inspector.trusted_base(dockerfile, manifest_file, config_file)

    def test_pinned_index_must_authorize_the_exact_linux_amd64_manifest(self):
        config = oci.encode({"rootfs": {"diff_ids": []}, "history": []})
        manifest = oci.encode({
            "schemaVersion": 2,
            "config": {"digest": "sha256:" + hashlib.sha256(config).hexdigest(), "size": len(config)},
            "layers": [],
        })
        descriptor = {
            "mediaType": oci.MANIFEST,
            "digest": "sha256:" + hashlib.sha256(manifest).hexdigest(),
            "size": len(manifest),
            "platform": {"os": "linux", "architecture": "amd64"},
        }
        index = {"schemaVersion": 2, "mediaType": oci.INDEX, "manifests": [descriptor]}
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            dockerfile, reference_file, manifest_file, config_file = (root / name for name in (
                "Dockerfile", "reference.json", "manifest.json", "config.json"
            ))
            manifest_file.write_bytes(manifest)
            config_file.write_bytes(config)

            def use_index(value):
                raw = oci.encode(value)
                reference_file.write_bytes(raw)
                dockerfile.write_text(
                    "FROM example.invalid/base:1.0@sha256:"
                    + hashlib.sha256(raw).hexdigest() + " AS runtime\n",
                    encoding="utf-8",
                )

            use_index(index)
            inspector.trusted_base(dockerfile, manifest_file, config_file, reference_file)

            for change in ("platform", "size", "digest", "media_type", "duplicate"):
                with self.subTest(change=change):
                    invalid = copy.deepcopy(index)
                    selected = invalid["manifests"][0]
                    if change == "platform":
                        selected["platform"]["architecture"] = "arm64"
                    elif change == "size":
                        selected["size"] += 1
                    elif change == "digest":
                        selected["digest"] = "sha256:" + "0" * 64
                    elif change == "media_type":
                        selected["mediaType"] = "application/example"
                    else:
                        invalid["manifests"].append(copy.deepcopy(selected))
                    use_index(invalid)
                    with self.assertRaises(oci.NormalizationError):
                        inspector.trusted_base(dockerfile, manifest_file, config_file, reference_file)

            use_index(index)
            reference_file.write_bytes(reference_file.read_bytes() + b" ")
            with self.assertRaises(oci.NormalizationError):
                inspector.trusted_base(dockerfile, manifest_file, config_file, reference_file)


if __name__ == "__main__":
    unittest.main()
