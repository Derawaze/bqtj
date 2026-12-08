"""可选ddddocr适配器：只处理调用方指定的本地图像，不下载或提交验证码。"""
import contextlib
import argparse
import io
import json
from pathlib import Path
import sys


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--model", choices=("default", "beta"), default="default")
    args = parser.parse_args()
    # 第三方初始化/识别输出不能污染协议，也不落盘。
    try:
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            import ddddocr
            recognizer = ddddocr.DdddOcr(show_ad=False, beta=args.model == "beta")
    except Exception:
        return 3
    print(json.dumps({"status": "ready", "protocol": 1}), flush=True)
    for line in sys.stdin:
        number = None
        try:
            request = json.loads(line)
            number = request["id"]
            with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                text = recognizer.classification(Path(request["image"]).read_bytes())
            response = {"id": number, "status": "ok", "text": text} if text else {
                "id": number, "status": "reject"}
        except Exception:
            response = {"id": number, "status": "error"}
        print(json.dumps(response), flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
