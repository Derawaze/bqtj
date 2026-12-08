"""合成PNG和虚构识别器验证分母、超时隔离与无正文报告。"""
import hashlib
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest
from unittest import mock
import zlib

from evaluate import evaluate, load_samples, main


def png(pixel):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 0, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(bytes((0, pixel)))) + chunk(b"IEND", b""))


class EvaluationTests(unittest.TestCase):
    """离线工具契约，不将合成测试当作模型准确率。"""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="synthetic-", dir=Path(__file__).parent)
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.command = [sys.executable, str(Path(__file__).with_name("synthetic_worker.py"))]

    def manifest(self, modes):
        rows = []
        for index, (mode, label) in enumerate(modes):
            data = png(index)
            (self.root / (mode + ".png")).write_bytes(data)
            rows.append(dict(image=mode + ".png", label=label, sha256=hashlib.sha256(data).hexdigest()))
        path = self.root / "samples.json"
        path.write_text(json.dumps(rows), encoding="utf-8")
        return path

    def test_counts_restart_and_private_report(self):
        path = self.manifest([(x, "FAKE" if x != "incorrect" else "PRIVATE-LABEL") for x in
                              ("correct", "incorrect", "reject", "error", "timeout", "wrong-id", "after")])
        result = evaluate(path, self.command, startup_timeout=5, timeout=.15)
        self.assertEqual([result[x] for x in ("total", "correct", "incorrect", "rejected", "timeout", "error")],
                         [7, 2, 1, 1, 1, 2])
        self.assertEqual(result["exact_accuracy"], 2 / 7)
        self.assertEqual(result["coverage"], 3 / 7)
        self.assertEqual(result["latency"]["startup"]["count"], 3)
        self.assertEqual(result["latency"]["cold_inference"]["count"], 3)
        self.assertNotIn("FAKE", json.dumps(result))
        self.assertNotIn("PRIVATE-LABEL", json.dumps(result))

    def test_startup_timeout_in_denominator(self):
        path = self.manifest([("first", "FAKE")])
        result = evaluate(path, self.command + ["startup-timeout"], startup_timeout=.1)
        self.assertEqual(result["timeout"], 1)
        self.assertEqual(result["exact_accuracy"], 0)
        self.assertEqual(result["latency"]["cold_inference"]["count"], 0)

    def test_invalid_protocol(self):
        result = evaluate(self.manifest([("malformed", "FAKE")]), self.command, 5, .5)
        self.assertEqual(result["error"], 1)

    def test_case_insensitive_comparison_is_explicit(self):
        path = self.manifest([("correct", "fake")])
        strict = evaluate(path, self.command, 5, .5)
        relaxed = evaluate(path, self.command, 5, .5, comparison="case-insensitive")
        self.assertEqual(strict["correct"], 0)
        self.assertEqual(strict["incorrect"], 1)
        self.assertEqual(strict["comparison"], "case-sensitive-exact")
        self.assertEqual(relaxed["correct"], 1)
        self.assertEqual(relaxed["comparison"], "case-insensitive-exact")

    def test_missing_adapter_in_denominator(self):
        result = evaluate(self.manifest([("first", "FAKE")]), ["nonexistent-captcha-evaluation-program"])
        self.assertEqual(result["error"], 1)

    def test_hash_and_path_validation(self):
        path = self.manifest([("first", "FAKE")])
        rows = json.loads(path.read_text())
        rows[0]["image"] = "../outside.png"
        path.write_text(json.dumps(rows))
        with self.assertRaises(ValueError):
            load_samples(path)

        path = self.manifest([("first", "FAKE")])
        (self.root / "first.png").write_bytes(png(12))
        with self.assertRaises(ValueError):
            load_samples(path)

    def test_cli_existing_output_preserved(self):
        path = self.manifest([("first", "FAKE")])
        # 包含清单同路径、已有PNG与已有报告，任何情况都不得覆盖。
        existing_report = self.root / "report.json"
        existing_report.write_text("existing-report", encoding="utf-8")
        for output in (path, self.root / "first.png", existing_report):
            with self.subTest(output=output.name):
                original = output.read_bytes()
                with mock.patch("sys.argv", ["evaluate.py", str(path), "--output", str(output)]), \
                        mock.patch("evaluate.evaluate", return_value={"total": 1}), \
                        mock.patch("sys.stderr"):
                    self.assertEqual(main(), 2)
                self.assertEqual(output.read_bytes(), original)

    def test_cli_new_output(self):
        path = self.manifest([("first", "FAKE")])
        for model in ("default", "beta"):
            with self.subTest(model=model):
                output = self.root / (model + "-report.json")
                with mock.patch("sys.argv", ["evaluate.py", str(path), "--output", str(output), "--model", model]), \
                        mock.patch("evaluate.evaluate", return_value={"total": 1}) as run:
                    self.assertEqual(main(), 0)
                self.assertEqual(run.call_args.args[1][-2:], ["--model", model])
                self.assertEqual(json.loads(output.read_text()), {"total": 1, "model": model})


if __name__ == "__main__":
    unittest.main()
