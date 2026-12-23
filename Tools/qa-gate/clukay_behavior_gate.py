"""Load all six local Clukay skins and assert that TouchHead changes the rendered pose."""
import json
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path
from PIL import Image, ImageChops

root = Path(__file__).resolve().parents[2]
exe = Path(sys.argv[1] if len(sys.argv) > 1 else root / "Builds/DeskPet.exe").resolve()
out = Path(sys.argv[2] if len(sys.argv) > 2 else root / "UnityLogs/clukay-behavior").resolve()
out.mkdir(parents=True, exist_ok=True)
def _free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


port = _free_port()
proc = subprocess.Popen([str(exe), "--no-tray", "--control-port", str(port), "--userdata", str((root / "UserData").resolve())])
base = f"http://127.0.0.1:{port}"

def post(path, payload):
    req = urllib.request.Request(base + path, json.dumps(payload).encode(),
        headers={"Content-Type": "application/json"}, method="POST")
    with urllib.request.urlopen(req, timeout=40) as response:
        return json.loads(response.read())

def capture(path):
    Path(path).write_bytes(urllib.request.urlopen(
        base + "/capture.png?width=520&height=746", timeout=20).read())

exit_code = 1
try:
    for _ in range(150):
        try:
            if json.loads(urllib.request.urlopen(base + "/health", timeout=1).read()).get("ready"):
                break
        except Exception:
            time.sleep(.2)
    results = []
    for index in range(6):
        cid = f"clukay_110520{index}"
        stem = out / cid
        post("/character/load", {"id": cid, "forceReload": True})
        time.sleep(.4)
        idle = Path(str(stem) + "_idle.png")
        capture(idle)
        post("/anim/play", {"clip": "TouchHead", "loop": False})
        time.sleep(.8)
        action = Path(str(stem) + "_touchhead.png")
        capture(action)
        gray = ImageChops.difference(Image.open(idle).convert("RGB"),
            Image.open(action).convert("RGB")).convert("L")
        getter = getattr(gray, "get_flattened_data", None) or gray.getdata
        changed = sum(1 for value in getter() if value > 12)
        manifest = json.loads((root / "UserData/Characters" / cid / "pet.manifest.json").read_text("utf8"))
        ok = changed > 100
        results.append({"id": cid, "displayName": manifest["displayName"],
            "touchHeadChangedPixels": changed, "expressionsEnabled": bool(manifest["expression"]["presets"]), "ok": ok})
        print(cid, manifest["displayName"], "touchHead changed", changed, "PASS" if ok else "FAIL")
    report = {"ok": all(row["ok"] for row in results), "characters": results}
    (out / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", "utf8")
    print("report", out / "report.json", "ok=", report["ok"])
    exit_code = 0 if report["ok"] else 1
finally:
    proc.terminate()
    try:
        proc.wait(timeout=8)
    except subprocess.TimeoutExpired:
        proc.kill()
raise SystemExit(exit_code)
