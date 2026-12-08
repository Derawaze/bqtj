"""纯离线验证码评测：管理隔离工作进程，只输出聚合指标。"""
import argparse
import hashlib
import json
import math
from pathlib import Path
import queue
import subprocess
import sys
import threading
import time


class Worker:
    """单个串行识别进程；超时即销毁，旧响应不能进入下一次请求。"""

    def __init__(self, command, startup_timeout):
        self.process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        stderr=subprocess.DEVNULL, text=True, encoding="utf-8",
                                        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        self.messages = queue.Queue()
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()
        try:
            if self.receive(startup_timeout) != {"status": "ready", "protocol": 1}:
                raise ValueError("protocol")
        except BaseException:
            self.close()
            raise

    def _read(self):
        # 每条响应限长；第三方输出与异常正文均不写进报告。
        try:
            while True:
                line = self.process.stdout.readline(65537)
                if not line or len(line) > 65536:
                    self.messages.put(None)
                    return
                self.messages.put(line)
        except (ValueError, OSError):
            self.messages.put(None)

    def receive(self, timeout):
        try:
            line = self.messages.get(timeout=timeout)
        except queue.Empty:
            raise TimeoutError from None
        if line is None:
            raise ValueError("protocol")
        return json.loads(line)

    def recognize(self, number, path, timeout):
        self.process.stdin.write(json.dumps({"id": number, "image": str(path)}) + "\n")
        self.process.stdin.flush()
        response = self.receive(timeout)
        if not isinstance(response, dict) or response.get("id") != number:
            raise ValueError("protocol")
        status = response.get("status")
        if status not in ("ok", "reject", "error"):
            raise ValueError("protocol")
        if status == "ok" and (not isinstance(response.get("text"), str) or not response["text"]):
            raise ValueError("protocol")
        return response

    def close(self):
        if self.process.poll() is None:
            self.process.kill()
        self.process.wait()
        self.process.stdin.close()
        self.process.stdout.close()
        self.reader.join(timeout=1)


def load_samples(manifest):
    """仅接受清单同目录树内、哈希一致的PNG；不扫描现场或读取任意外部路径。"""
    root = manifest.resolve().parent
    items = json.loads(manifest.read_text(encoding="utf-8-sig"))
    if not isinstance(items, list) or not items:
        raise ValueError("manifest")
    samples, hashes = [], set()
    for item in items:
        path = (root / item["image"]).resolve()
        if not path.is_relative_to(root) or path.suffix.lower() != ".png":
            raise ValueError("image")
        data = path.read_bytes()
        digest = hashlib.sha256(data).hexdigest()
        if not data.startswith(b"\x89PNG\r\n\x1a\n") or digest != item["sha256"] or digest in hashes:
            raise ValueError("image")
        if not isinstance(item["label"], str) or not item["label"]:
            raise ValueError("label")
        hashes.add(digest)
        samples.append((path, item["label"]))
    return samples


def latency(values):
    """采用最近秩分位数；保留样本数，避免少量样本的分位数被误读。"""
    ordered = sorted(values)
    return {"count": len(values), **{key: (ordered[math.ceil(len(ordered) * fraction) - 1]
            if ordered else None) for key, fraction in (("p50_ms", .5), ("p95_ms", .95))}}


def evaluate(manifest, command, startup_timeout=45, timeout=5, comparison="exact"):
    """整串严格匹配；拒识、超时、协议错误、启动失败均保留在总分母。"""
    samples = load_samples(Path(manifest))
    if comparison not in ("exact", "case-insensitive"):
        raise ValueError("comparison")
    counts = dict(correct=0, incorrect=0, rejected=0, timeout=0, error=0)
    timings = {name: [] for name in ("startup", "cold_inference", "warm_inference")}
    worker = None
    try:
        for number, (path, label) in enumerate(samples, 1):
            cold = worker is None
            if cold:
                begin = time.perf_counter()
                try:
                    worker = Worker(command, startup_timeout)
                except TimeoutError:
                    counts["timeout"] += 1
                    timings["startup"].append((time.perf_counter() - begin) * 1000)
                    continue
                except (OSError, ValueError, TypeError):
                    counts["error"] += 1
                    timings["startup"].append((time.perf_counter() - begin) * 1000)
                    continue
                timings["startup"].append((time.perf_counter() - begin) * 1000)
            begin = time.perf_counter()
            try:
                response = worker.recognize(number, path, timeout)
                status = response["status"]
                if status == "ok":
                    # 大小写策略必须显式选择，不能在成绩不佳时悄悄放宽原始标注。
                    candidate = response["text"]
                    matches = candidate == label if comparison == "exact" else candidate.casefold() == label.casefold()
                    counts["correct" if matches else "incorrect"] += 1
                else:
                    counts["rejected" if status == "reject" else "error"] += 1
            except TimeoutError:
                counts["timeout"] += 1
                worker.close()
                worker = None
            except (OSError, ValueError, TypeError):
                counts["error"] += 1
                worker.close()
                worker = None
            finally:
                timings["cold_inference" if cold else "warm_inference"].append(
                    (time.perf_counter() - begin) * 1000)
    finally:
        if worker:
            worker.close()
    total = len(samples)
    return {"schema": 1, "total": total, **counts, "exact_accuracy": counts["correct"] / total,
            "coverage": (counts["correct"] + counts["incorrect"]) / total,
            "latency": {key: latency(value) for key, value in timings.items()},
            "comparison": "case-sensitive-exact" if comparison == "exact" else "case-insensitive-exact",
            "contains_sample_text": False}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--timeout", type=float, default=5)
    parser.add_argument("--startup-timeout", type=float, default=45)
    parser.add_argument("--model", choices=("default", "beta"), default="default")
    parser.add_argument("--comparison", choices=("exact", "case-insensitive"), default="exact")
    args = parser.parse_args()
    if not all(math.isfinite(value) and value > 0 for value in (args.timeout, args.startup_timeout)):
        parser.error("timeouts must be positive and finite")
    try:
        result = evaluate(args.manifest, [sys.executable, str(Path(__file__).with_name("worker.py")), "--model", args.model],
                          args.startup_timeout, args.timeout, comparison=args.comparison)
        result["model"] = args.model
        # 独占创建，既不覆盖清单/图片，也避免检查存在与写入之间的竞争。
        with args.output.open("x", encoding="utf-8") as output:
            output.write(json.dumps(result, indent=2) + "\n")
    except (OSError, ValueError, KeyError, TypeError):
        print("evaluation-input-or-output-error", file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        print("evaluation-cancelled", file=sys.stderr)
        return 130
    return 0


if __name__ == "__main__":
    sys.exit(main())
