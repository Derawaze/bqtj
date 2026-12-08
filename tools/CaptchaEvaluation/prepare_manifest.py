"""将人工标注转换为离线评测清单，无法辨认的样本单独保留。"""
import argparse
import hashlib
import json
from pathlib import Path
import sys


def prepare(source, destination):
    """只处理已完成的本地标注；不把人工未知答案计为识别正确或错误。"""
    source = Path(source).resolve()
    root = source.parent
    rows = json.loads(source.read_text(encoding="utf-8-sig"))
    if not isinstance(rows, list) or not rows:
        raise ValueError("annotations")
    labeled, unreadable, hashes = [], [], set()
    for row in rows:
        path = (root / row["image"]).resolve()
        if not path.is_relative_to(root) or path.suffix.lower() != ".png":
            raise ValueError("image")
        data = path.read_bytes()
        digest = hashlib.sha256(data).hexdigest()
        if not data.startswith(b"\x89PNG\r\n\x1a\n") or digest != row["sha256"] or digest in hashes:
            raise ValueError("image")
        hashes.add(digest)
        sample = {"image": path.relative_to(root).as_posix(), "sha256": digest}
        if row["status"] == "labeled" and isinstance(row.get("label"), str) and row["label"]:
            labeled.append({**sample, "label": row["label"]})
        elif row["status"] == "unreadable" and not row.get("label"):
            unreadable.append(sample)
        else:
            raise ValueError("annotation-pending-or-invalid")
    # 清单路径相对标注目录，保持与现有evaluate入口一致；新目录防止覆盖任何样本。
    destination = Path(destination).resolve()
    if destination.parent != root:
        raise ValueError("output-directory")
    destination.mkdir()
    # 通过../引用同一批原图会被evaluate的目录边界拒绝，因此将纯裁剪复制到新清单目录。
    for row in labeled + unreadable:
        original = root / row["image"]
        target = destination / row["image"]
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(original.read_bytes())
    (destination / "samples.json").write_text(json.dumps(labeled, ensure_ascii=False, indent=2), encoding="utf-8")
    (destination / "unreadable.json").write_text(json.dumps(unreadable, indent=2), encoding="utf-8")
    summary = {"total": len(rows), "labeled": len(labeled), "unreadable": len(unreadable)}
    (destination / "annotation-summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("annotations", type=Path)
    parser.add_argument("output_directory", type=Path)
    args = parser.parse_args()
    try:
        print(json.dumps(prepare(args.annotations, args.output_directory)))
    except (OSError, ValueError, KeyError, TypeError):
        print("annotation-input-or-output-error", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())
