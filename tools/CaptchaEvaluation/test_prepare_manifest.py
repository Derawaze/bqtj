"""用合成图片验证人工标注接缝，不读取真实验证码或答案。"""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from evaluate import load_samples
from prepare_manifest import prepare
from test_evaluate import png


class AnnotationTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="annotations-", dir=Path(__file__).parent)
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.source = self.root / "annotations.json"
        self.destination = self.root / "evaluation"

    def write_annotations(self, statuses):
        rows = []
        for index, status in enumerate(statuses):
            data = png(index)
            name = f"{index:03}.png"
            (self.root / name).write_bytes(data)
            rows.append({"image": name, "sha256": hashlib.sha256(data).hexdigest(),
                         "status": status, "label": "Ab3D" if status == "labeled" else ""})
        self.source.write_text(json.dumps(rows), encoding="utf-8")
        return rows

    def test_separates_unknown_answers_and_preserves_exact_label(self):
        self.write_annotations(["labeled", "unreadable"])
        self.assertEqual(prepare(self.source, self.destination), {"total": 2, "labeled": 1, "unreadable": 1})
        samples = load_samples(self.destination / "samples.json")
        self.assertEqual(len(samples), 1)
        self.assertEqual(samples[0][1], "Ab3D")
        unknown = json.loads((self.destination / "unreadable.json").read_text())
        self.assertEqual(len(unknown), 1)
        self.assertNotIn("label", unknown[0])

    def test_pending_answers_do_not_create_partial_dataset(self):
        self.write_annotations(["labeled", "pending"])
        with self.assertRaises(ValueError):
            prepare(self.source, self.destination)
        self.assertFalse(self.destination.exists())

    def test_rejects_modified_sample_or_conflicting_unknown_label(self):
        rows = self.write_annotations(["unreadable"])
        rows[0]["label"] = "invented-answer"
        self.source.write_text(json.dumps(rows))
        with self.assertRaises(ValueError):
            prepare(self.source, self.destination)
        self.write_annotations(["labeled"])
        (self.root / "000.png").write_bytes(png(10))
        with self.assertRaises(ValueError):
            prepare(self.source, self.destination)

    def test_existing_output_is_not_overwritten(self):
        self.write_annotations(["labeled"])
        self.destination.mkdir()
        marker = self.destination / "keep.txt"
        marker.write_text("unchanged")
        with self.assertRaises(FileExistsError):
            prepare(self.source, self.destination)
        self.assertEqual(marker.read_text(), "unchanged")


if __name__ == "__main__":
    unittest.main()
