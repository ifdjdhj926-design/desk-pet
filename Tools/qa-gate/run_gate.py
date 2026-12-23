#!/usr/bin/env python3
"""Phase 1/2 多角色自动化门禁（T1.4）。

流程：
  1. 启动 DeskPet.exe（或复用 --url 指定的运行中实例）
  2. 遍历 UserData/Characters/ 下全部合法角色（或 --character 指定的角色 ID）
  3. 逐个加载 → 切换 front/yaw45/yaw135 三机位 → 抓取透明 PNG
  4. 断言：四角 Alpha==0 / 中心存在 Alpha==255 / 非品红错误材质 / springClaimOverlap==0 / 进程存活
  5. 调用 contact_sheet.py 生成棋盘格联络表，并输出 UserData/gate-reports/phase1-run-gate.json

用法：
  python Tools/qa-gate/run_gate.py
  python Tools/qa-gate/run_gate.py --character snowbreak_lyfe --exe Builds/DeskPet.exe
"""

import argparse
import json
import socket
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

from PIL import Image

SCRIPT_DIR = Path(__file__).resolve().parent
PROJECT_ROOT = SCRIPT_DIR.parent.parent
PRESETS = ("front", "yaw45", "yaw135")
CORNER_PATCH = 4
READY_TIMEOUT_SEC = 40.0


def free_port() -> int:
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def http_get(url: str, timeout: float = 30.0) -> bytes:
    with urllib.request.urlopen(url, timeout=timeout) as r:
        return r.read()


def http_get_json(url: str, timeout: float = 30.0) -> dict:
    return json.loads(http_get(url, timeout=timeout).decode("utf-8"))


def http_post_json(url: str, payload: dict, timeout: float = 65.0) -> dict:
    data = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(
        url, data=data, headers={"Content-Type": "application/json"}, method="POST"
    )
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read().decode("utf-8"))


def wait_ready(base_url: str, timeout_sec: float = READY_TIMEOUT_SEC, proc=None) -> bool:
    """轮询 /health 直到就绪；传入 proc 时进程提前退出会立即返回 False。"""
    deadline = time.time() + timeout_sec
    while time.time() < deadline:
        if proc is not None and proc.poll() is not None:
            return False
        try:
            h = http_get_json(f"{base_url}/health", timeout=3.0)
            if h.get("ok") and h.get("ready"):
                return True
        except Exception:
            pass
        time.sleep(0.35)
    return False


def launch_exe(exe: Path, port: int, userdata: Path) -> "subprocess.Popen":
    """拉起 DeskPet.exe。

    AppConfig.cs 只识别空格分隔的参数形式（`--control-port 18723` /
    `--userdata <dir>`），写成 `--control-port=18723` 会被静默忽略 —— 控制端口
    因此不会启动，门禁会白等 40s 后超时。此处必须用空格分隔。
    """
    cmd = [str(exe), "--no-tray", "--control-port", str(port), "--userdata", str(userdata)]
    print(f"[gate] launch: {' '.join(cmd)}")
    return subprocess.Popen(cmd)


def write_report(path: Path, report: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"\nReport written -> {path} (ok={report['ok']})")


def analyze_png(path: Path) -> dict:
    img = Image.open(path).convert("RGBA")
    w, h = img.size
    a = img.getchannel("A")
    px = a.load()

    corners = []
    for x0, y0 in ((0, 0), (w - CORNER_PATCH, 0), (0, h - CORNER_PATCH), (w - CORNER_PATCH, h - CORNER_PATCH)):
        total = 0
        for y in range(y0, y0 + CORNER_PATCH):
            for x in range(x0, x0 + CORNER_PATCH):
                total += px[x, y]
        corners.append(total / float(CORNER_PATCH * CORNER_PATCH))

    cx0, cx1 = int(w * 0.25), int(w * 0.75)
    cy0, cy1 = int(h * 0.12), int(h * 0.88)
    opaque = 0
    magenta = 0
    rgb_px = img.load()
    for y in range(cy0, cy1, 2):
        for x in range(cx0, cx1, 2):
            r, g, b, av = rgb_px[x, y]
            if av == 255:
                opaque += 1
                if r >= 250 and g <= 5 and b >= 250:
                    magenta += 1

    return {
        "size": [w, h],
        "corner_max_alpha": round(max(corners), 2),
        "opaque_pixels": opaque,
        "magenta_pixels": magenta,
        "error_material": opaque > 0 and (magenta / max(1, opaque)) > 0.15,
    }


def discover_characters(userdata_dir: Path, filter_ids: list, include_hidden: bool = False) -> list:
    chars_dir = userdata_dir / "Characters"
    found = []
    seen = set()
    if not chars_dir.exists():
        return found
    for mf in sorted(chars_dir.rglob("pet.manifest.json")):
        try:
            data = json.loads(mf.read_text(encoding="utf-8"))
            cid = data.get("id", "").strip()
            if not cid:
                continue
            if cid in seen:
                continue
            if not include_hidden and not filter_ids and bool(data.get("hidden", False)):
                continue
            if filter_ids and cid not in filter_ids:
                continue
            seen.add(cid)
            found.append({"id": cid, "dir": str(mf.parent), "loader": data.get("loader", "")})
        except Exception:
            continue
    return found


def main() -> int:
    ap = argparse.ArgumentParser(description="DeskPet multi-character QA gate (T1.4)")
    ap.add_argument("--exe", default=str(PROJECT_ROOT / "Builds" / "DeskPet.exe"))
    ap.add_argument("--userdata", default=str(PROJECT_ROOT / "UserData"))
    ap.add_argument("--out", default=str(PROJECT_ROOT / "UserData" / "gate-reports"))
    ap.add_argument("--url", default="", help="复用已启动实例的控制地址，如 http://127.0.0.1:18723")
    ap.add_argument("--character", action="append", default=[], help="只测指定角色 ID，可多次传入")
    ap.add_argument("--include-hidden", action="store_true", help="包含 manifest 中标记 hidden=true 的角色")
    ap.add_argument("--width", type=int, default=520)
    ap.add_argument("--height", type=int, default=746)
    args = ap.parse_args()

    if args.width <= 0 or args.height <= 0:
        print("[ERROR] --width/--height must be positive")
        return 2

    userdata = Path(args.userdata).resolve()
    out_dir = Path(args.out).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    report_path = out_dir / "phase1-run-gate.json"

    report = {
        "ok": True,
        "characters": [],
        "timestamp": time.strftime("%Y-%m-%dT%H:%M:%S"),
        "userdata": str(userdata),
        "exe": "" if args.url else str(Path(args.exe).resolve()),
        "error": "",
    }

    def abort(message: str, code: int = 2) -> int:
        """环境/启动类失败也落一份 JSON 报告，便于 CI 归档与回溯。"""
        print(f"[ERROR] {message}")
        report["ok"] = False
        report["error"] = message
        write_report(report_path, report)
        return code

    chars = discover_characters(userdata, args.character, include_hidden=args.include_hidden)
    if not chars:
        return abort(f"No character manifests found under {userdata / 'Characters'}")

    proc = None
    base_url = args.url.rstrip("/")
    if not base_url:
        exe = Path(args.exe).resolve()
        if not exe.is_file():
            return abort(f"Executable not found: {exe}")
        port = free_port()
        base_url = f"http://127.0.0.1:{port}"
        report["port"] = port
        proc = launch_exe(exe, port, userdata)
        if not wait_ready(base_url, proc=proc):
            exit_code = proc.poll()
            if exit_code is None:
                proc.terminate()
            return abort(
                f"DeskPet.exe did not become ready within {READY_TIMEOUT_SEC:.0f}s "
                f"(exitCode={exit_code})"
            )
    elif not wait_ready(base_url, timeout_sec=15.0):
        return abort(f"Instance at {base_url} is not ready")

    report["baseUrl"] = base_url
    captured_pngs = []

    try:
        for ch in chars:
            cid = ch["id"]
            ch_res = {"id": cid, "loader": ch["loader"], "ok": True, "views": {}, "checks": []}
            print(f"\n=== Character: {cid} ({ch['loader']}) ===")
            try:
                load_resp = http_post_json(f"{base_url}/character/load", {"id": cid})
                ch_res["load_resp"] = load_resp
                if not load_resp.get("ok", False):
                    raise RuntimeError(f"load returned ok=false: {load_resp}")
                time.sleep(0.8)

                telem = http_get_json(f"{base_url}/telemetry")
                ch_res["telemetry"] = telem
                overlap = telem.get("springClaimOverlap", 0)
                overlap_ok = overlap == 0
                ch_res["checks"].append(
                    {"name": "spring_claim_overlap_zero", "ok": overlap_ok, "value": overlap}
                )
                if not overlap_ok:
                    ch_res["ok"] = False
                    print(f"  [FAIL] springClaimOverlap={overlap} (SpringBone 与 XPBD 认领骨骼冲突)")

                for preset in PRESETS:
                    http_post_json(
                        f"{base_url}/camera/set",
                        {"preset": preset, "yawDeg": 0, "pitchDeg": 0, "distance": 0},
                    )
                    time.sleep(0.25)
                    png_bytes = http_get(
                        f"{base_url}/capture.png?width={args.width}&height={args.height}"
                    )
                    png_path = out_dir / f"run_{cid}_{preset}.png"
                    png_path.write_bytes(png_bytes)
                    captured_pngs.append(png_path)

                    stats = analyze_png(png_path)
                    ch_res["views"][preset] = stats
                    view_ok = (
                        stats["corner_max_alpha"] == 0.0
                        and stats["opaque_pixels"] > 0
                        and not stats["error_material"]
                    )
                    mark = "PASS" if view_ok else "FAIL"
                    print(
                        f"  [{mark}] {preset}: cornerMaxA={stats['corner_max_alpha']} "
                        f"opaque={stats['opaque_pixels']} magenta={stats['magenta_pixels']}"
                    )
                    if not view_ok:
                        ch_res["ok"] = False
            except Exception as exc:
                # 单角色失败不应中断整轮门禁（角色崩溃/超时都只记失败）
                ch_res["ok"] = False
                ch_res["error"] = f"{type(exc).__name__}: {exc}"
                print(f"  [FAIL] {cid}: {ch_res['error']}")

            if not ch_res["ok"]:
                report["ok"] = False
            report["characters"].append(ch_res)

        alive = proc is None or proc.poll() is None
        report["processAlive"] = alive
        if not alive:
            report["ok"] = False
            print("[FAIL] DeskPet.exe exited during the gate run")
    finally:
        if proc is not None:
            if proc.poll() is None:
                proc.terminate()
            try:
                proc.wait(timeout=8)
            except subprocess.TimeoutExpired:
                proc.kill()
                try:
                    proc.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    pass

    if captured_pngs:
        contact_script = SCRIPT_DIR / "contact_sheet.py"
        if contact_script.is_file():
            sheet_out = out_dir / "phase1-contact-sheet.png"
            sheet_res = subprocess.run(
                [
                    sys.executable,
                    str(contact_script),
                    "--dir",
                    str(out_dir),
                    "--pattern",
                    "run_*.png",
                    "--out",
                    str(sheet_out),
                ],
                check=False,
                capture_output=True,
                text=True,
            )
            report["contactSheet"] = {"path": str(sheet_out), "exitCode": sheet_res.returncode}
            if sheet_res.returncode != 0:
                print(f"[WARN] contact_sheet.py failed (code {sheet_res.returncode})")

    report["finishedAt"] = time.strftime("%Y-%m-%dT%H:%M:%S")
    write_report(report_path, report)
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
