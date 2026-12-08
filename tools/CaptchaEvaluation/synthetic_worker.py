"""仅供测试的虚构识别器，按文件名模拟结果，不加载任何真实模型。"""
import json
from pathlib import Path
import sys
import time

if len(sys.argv) > 1 and sys.argv[1] == "startup-timeout":
    time.sleep(60)
print(json.dumps({"status": "ready", "protocol": 1}), flush=True)
for line in sys.stdin:
    request = json.loads(line)
    mode = Path(request["image"]).stem
    if mode == "timeout":
        time.sleep(60)
    response = {"id": request["id"], "status": "ok", "text": "FAKE"}
    if mode == "reject":
        response = {"id": request["id"], "status": "reject"}
    elif mode == "error":
        response = {"id": request["id"], "status": "error"}
    elif mode == "wrong-id":
        response["id"] += 1
    elif mode == "malformed":
        print("invalid-json", flush=True)
        continue
    print(json.dumps(response), flush=True)
